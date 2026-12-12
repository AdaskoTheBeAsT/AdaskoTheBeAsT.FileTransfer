using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace AdaskoTheBeAsT.FileTransfer.Source.Multipart;

/// <summary>Streams multipart/form-data file sections into caller-provided storage.</summary>
public sealed class MultipartUploadReader
{
    private const int BufferSize = 64 * 1024;
    private static readonly MultipartUploadOptions DefaultOptions = new();

    private static readonly Encoding Utf8 = new UTF8Encoding(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    /// <summary>
    /// Reads the request body once. Call before model binding or middleware reads the form.
    /// On failure, the reader attempts to delete all destinations it created, in reverse order.
    /// If cleanup also fails, an AggregateException contains the original and cleanup failures.
    /// An optional custom progress reporter participates in the operation; if it throws, the upload fails.
    /// </summary>
    public async Task<MultipartUploadResult> ReadAsync(
        HttpRequest request,
        IMultipartUploadStorage storage,
        MultipartUploadOptions? options = null,
        IMultipartUploadProgress? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(storage);
        options ??= DefaultOptions;
        options.Validate();

        var requestAborted = request.HttpContext.RequestAborted;
        using var linked = cancellationToken.CanBeCanceled && requestAborted.CanBeCanceled &&
                           cancellationToken != requestAborted
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, requestAborted)
            : null;
        var token = linked?.Token ?? (cancellationToken.CanBeCanceled ? cancellationToken : requestAborted);
        token.ThrowIfCancellationRequested();

        var contentLength = request.ContentLength;
        if (contentLength > options.MaxRequestBytes)
        {
            throw new MultipartUploadException(MultipartUploadError.RequestTooLarge, "The request is too large.");
        }

        var boundary = GetBoundary(request.ContentType);
        using var body = new LimitedRequestStream(request.Body, options.MaxRequestBytes);
        var reader = new MultipartReader(boundary, body);
        var files = new List<UploadedMultipartFile>();
        var fields = new List<MultipartFormField>();
        var keys = new List<string>();
        var progressState =
            progress is null ? null : new ProgressState(progress, options.ProgressInterval, contentLength);
        long[]? fileSizes = null;
        var rented = ArrayPool<byte>.Shared.Rent(BufferSize);
        var buffer = rented.AsMemory(0, BufferSize);

        try
        {
            if (progressState is not null && !options.RequireFileSizeManifest)
            {
                await progressState.ReportAsync(MultipartUploadStage.Started, token).ConfigureAwait(false);
            }

            while (await ReadSectionAsync(reader, token).ConfigureAwait(false) is { } section)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                    || !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase)
                    || HeaderUtilities.RemoveQuotes(disposition.Name).Value is not { Length: > 0 } name)
                {
                    throw InvalidMultipart();
                }

                var isFile = disposition.FileNameStar.HasValue || disposition.FileName.HasValue;
                if (options.RequireFileSizeManifest && fileSizes is null)
                {
                    if (isFile || name != "__uploadFileSizes")
                    {
                        throw InvalidManifest();
                    }

                    var manifest = await ReadFieldAsync(section.Body, buffer, options.MaxFieldBytes, token)
                        .ConfigureAwait(false);
                    fileSizes = ParseManifest(manifest, options);
                    if (progressState is not null)
                    {
                        progressState.SetDeclaredFileBytes(fileSizes.Sum());
                        await progressState.ReportAsync(MultipartUploadStage.Started, token).ConfigureAwait(false);
                    }
                }
                else if (isFile)
                {
                    if (files.Count == options.MaxFiles)
                    {
                        throw new MultipartUploadException(
                            MultipartUploadError.TooManyFiles,
                            "Too many file sections.");
                    }

                    if (fileSizes is not null && files.Count >= fileSizes.Length)
                    {
                        throw InvalidManifest();
                    }

                    var fileName = HeaderUtilities.RemoveQuotes(
                        disposition.FileNameStar.HasValue ? disposition.FileNameStar : disposition.FileName).Value;
                    if (string.IsNullOrEmpty(fileName))
                    {
                        throw InvalidMultipart();
                    }

                    var metadata = new MultipartFileMetadata(name, fileName, section.ContentType);
                    var target = await storage.CreateAsync(metadata, token).ConfigureAwait(false);
                    keys.Add(target.StorageKey);
                    var fileNumber = files.Count + 1;
                    var declaredSize = fileSizes?[files.Count];
                    long length;
                    await using (target.Stream.ConfigureAwait(false))
                    {
                        if (progressState is not null)
                        {
                            await progressState.ReportFileAsync(fileNumber, 0, declaredSize, false, token)
                                .ConfigureAwait(false);
                        }

                        length = await CopyFileAsync(
                            section.Body,
                            target.Stream,
                            buffer,
                            options.MaxFileBytes,
                            fileNumber,
                            declaredSize,
                            progressState,
                            token).ConfigureAwait(false);
                    }

                    if (declaredSize.HasValue && declaredSize != length)
                    {
                        throw InvalidManifest();
                    }

                    files.Add(new UploadedMultipartFile(metadata, target.StorageKey, length));
                    if (progressState is not null)
                    {
                        await progressState.ReportFileAsync(fileNumber, length, length, true, token)
                            .ConfigureAwait(false);
                    }
                }
                else
                {
                    if (fileSizes is not null && name == "__uploadFileSizes")
                    {
                        throw InvalidManifest();
                    }

                    if (fields.Count == options.MaxFields)
                    {
                        throw new MultipartUploadException(MultipartUploadError.TooManyFields, "Too many text fields.");
                    }

                    var value = await ReadFieldAsync(section.Body, buffer, options.MaxFieldBytes, token)
                        .ConfigureAwait(false);
                    fields.Add(new MultipartFormField(name, value));
                }
            }

            token.ThrowIfCancellationRequested();
            if (options.RequireFileSizeManifest && fileSizes?.Length != files.Count)
            {
                throw InvalidManifest();
            }

            if (progressState is not null)
            {
                await progressState.ReportAsync(MultipartUploadStage.Completed, token).ConfigureAwait(false);
            }

            return new MultipartUploadResult(files.AsReadOnly(), fields.AsReadOnly());
        }
        catch (Exception original)
        {
            List<Exception>? errors = null;
            for (var i = keys.Count - 1; i >= 0; i--)
            {
                try
                {
                    await storage.DeleteAsync(keys[i], CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception cleanupError)
                {
                    (errors ??= [original]).Add(cleanupError);
                }
            }

            if (errors is not null)
            {
                throw new AggregateException(
                    "The upload failed and one or more destinations could not be deleted.",
                    errors);
            }

            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    private static string GetBoundary(string? contentType)
    {
        if (!MediaTypeHeaderValue.TryParse(contentType, out var mediaType)
            || !mediaType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            throw new MultipartUploadException(
                MultipartUploadError.UnsupportedMediaType,
                "Expected multipart/form-data.");
        }

        // RFC 2046 allows up to 70 characters, including internal spaces but not trailing spaces.
        var boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value;
        if (boundary is not { Length: > 0 and <= 70 } || boundary[^1] == ' ')
        {
            throw InvalidMultipart();
        }

        foreach (var character in boundary)
        {
            if (!char.IsAsciiLetterOrDigit(character) && !" '()+_,-./:=?".Contains(character, StringComparison.Ordinal))
            {
                throw InvalidMultipart();
            }
        }

        return boundary;
    }

    private static async Task<MultipartSection?> ReadSectionAsync(
        MultipartReader reader,
        CancellationToken token)
    {
        try
        {
            return await reader.ReadNextSectionAsync(token).ConfigureAwait(false);
        }
        catch (Exception error) when (IsMultipartReadError(error))
        {
            token.ThrowIfCancellationRequested();
            throw InvalidMultipart(error);
        }
    }

    private static async ValueTask<int> ReadBodyAsync(
        Stream body,
        Memory<byte> buffer,
        CancellationToken token)
    {
        try
        {
            return await body.ReadAsync(buffer, token).ConfigureAwait(false);
        }
        catch (Exception error) when (IsMultipartReadError(error))
        {
            token.ThrowIfCancellationRequested();
            throw InvalidMultipart(error);
        }
    }

    private static bool IsMultipartReadError(Exception error) =>
        error is InvalidDataException or (IOException and not MultipartUploadException and not BadHttpRequestException);

    private static MultipartUploadException InvalidMultipart(Exception? error = null) =>
        new(MultipartUploadError.InvalidMultipart, "The multipart request is malformed.", error);

    private static MultipartUploadException InvalidManifest(Exception? error = null) =>
        new(
            MultipartUploadError.InvalidMultipart,
            "The multipart file-size manifest is invalid or does not match the received files.",
            error);

    private static long[] ParseManifest(
        string manifest,
        MultipartUploadOptions options)
    {
        long[]? sizes;
        try
        {
            sizes = JsonSerializer.Deserialize<long[]>(manifest);
        }
        catch (JsonException error) { throw InvalidManifest(error); }

        if (sizes is null || sizes.Length == 0 || sizes.Length > options.MaxFiles
            || sizes.Any(size => size <= 0 || size > options.MaxFileBytes)
            || sizes.Sum() > options.MaxRequestBytes)
        {
            throw InvalidManifest();
        }

        return sizes;
    }

    private static async Task<long> CopyFileAsync(
        Stream body,
        Stream destination,
        Memory<byte> buffer,
        long limit,
        int fileNumber,
        long? declaredSize,
        ProgressState? progress,
        CancellationToken token)
    {
        var length = 0L;
        while (await ReadBodyAsync(body, buffer, token).ConfigureAwait(false) is > 0 and var read)
        {
            if (read > limit - length)
            {
                throw new MultipartUploadException(MultipartUploadError.FileTooLarge, "A file section is too large.");
            }

            var block = buffer[..read];
            await destination.WriteAsync(block, token).ConfigureAwait(false);
            length += read;
            if (progress is not null)
            {
                await progress.Written(read, fileNumber, length, declaredSize, token).ConfigureAwait(false);
            }
        }

        return length;
    }

    private static async Task<string> ReadFieldAsync(
        Stream body,
        Memory<byte> buffer,
        int limit,
        CancellationToken token)
    {
        using var content = new MemoryStream();
        while (await ReadBodyAsync(body, buffer, token).ConfigureAwait(false) is > 0 and var read)
        {
            if (read > limit - content.Length)
            {
                throw new MultipartUploadException(MultipartUploadError.FieldTooLarge, "A text field is too large.");
            }

            content.Write(buffer.Span[..read]);
        }

        try
        {
            var bytes = content.GetBuffer().AsSpan(0, (int)content.Length);
            return Utf8.GetString(
                bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes);
        }
        catch (DecoderFallbackException error)
        {
            throw InvalidMultipart(error);
        }
    }

    private sealed class ProgressState(
        IMultipartUploadProgress reporter,
        TimeSpan interval,
        long? contentLength)
    {
        private long _written;
        private long _lastReport = Stopwatch.GetTimestamp();
        private long? _declaredFileBytes;

        public void SetDeclaredFileBytes(long total)
        {
            _declaredFileBytes = total;
            _lastReport = 0;
        }

        public async ValueTask Written(
            int bytes,
            int fileNumber,
            long fileBytes,
            long? declaredSize,
            CancellationToken token)
        {
            _written += bytes;
            if (Stopwatch.GetElapsedTime(_lastReport) < interval)
            {
                return;
            }

            _lastReport = Stopwatch.GetTimestamp();
            await reporter.ReportAsync(
                new MultipartUploadProgress(
                    MultipartUploadStage.Transferring,
                    fileNumber,
                    fileBytes,
                    _written,
                    contentLength) { DeclaredFileBytes = _declaredFileBytes },
                token).ConfigureAwait(false);
            if (!declaredSize.HasValue || fileBytes < declaredSize)
            {
                await ReportFileAsync(fileNumber, fileBytes, declaredSize, false, token).ConfigureAwait(false);
            }
        }

        public ValueTask ReportFileAsync(
            int fileNumber,
            long bytes,
            long? total,
            bool completed,
            CancellationToken token) =>
            reporter is IMultipartUploadFileProgress files
                ? files.ReportFileAsync(new(fileNumber, bytes, total, completed), token)
                : ValueTask.CompletedTask;

        public ValueTask ReportAsync(
            MultipartUploadStage stage,
            CancellationToken token) =>
            reporter.ReportAsync(
                new MultipartUploadProgress(stage, null, 0, _written, contentLength)
                {
                    DeclaredFileBytes = _declaredFileBytes
                },
                token);
    }
}
