using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace AdaskoTheBeAsT.FileTransfer.Source.Multipart;

/// <summary>Streams multipart/form-data file sections into caller-provided storage.</summary>
public sealed class MultipartUploadReader : IMultipartUploadReader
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

        using var linked = CreateLinkedCancellation(
            cancellationToken,
            request.HttpContext.RequestAborted,
            out var token);
        token.ThrowIfCancellationRequested();

        var contentLength = request.ContentLength;
        if (contentLength > options.MaxRequestBytes)
        {
            throw new MultipartUploadException(MultipartUploadError.RequestTooLarge, "The request is too large.");
        }

        var boundary = GetBoundary(request.ContentType);
        using var body = new LimitedRequestStream(request.Body, options.MaxRequestBytes);
        var reader = new MultipartReader(boundary, body);
        var progressState =
            progress is null ? null : new ProgressState(progress, options.ProgressInterval, contentLength);
        var rented = ArrayPool<byte>.Shared.Rent(BufferSize);
        var state = new ReadState(storage, options, progressState, rented.AsMemory(0, BufferSize));

        try
        {
            if (progressState is not null && !options.RequireFileSizeManifest)
            {
                await progressState.ReportAsync(MultipartUploadStage.Started, token).ConfigureAwait(false);
            }

            while (await ReadSectionAsync(reader, token).ConfigureAwait(false) is { } section)
            {
                await state.ProcessSectionAsync(section, token).ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();
            return await state.CompleteAsync(token).ConfigureAwait(false);
        }
        catch (Exception original)
        {
            await state.CleanupOnFailureAsync(original).ConfigureAwait(false);
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    private static CancellationTokenSource? CreateLinkedCancellation(
        CancellationToken cancellationToken,
        CancellationToken requestAborted,
        out CancellationToken effectiveToken)
    {
        if (cancellationToken.CanBeCanceled && requestAborted.CanBeCanceled && cancellationToken != requestAborted)
        {
            var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, requestAborted);
            effectiveToken = linked.Token;
            return linked;
        }

        effectiveToken = cancellationToken.CanBeCanceled ? cancellationToken : requestAborted;
        return null;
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

        if (boundary.Any(static character =>
                !char.IsAsciiLetterOrDigit(character)
                && !" '()+_,-./:=?".Contains(character, StringComparison.Ordinal)))
        {
            throw InvalidMultipart();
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

    private static bool IsMultipartReadError(Exception error) =>
        error is InvalidDataException or (IOException and not MultipartUploadException and not BadHttpRequestException);

    private static MultipartUploadException InvalidMultipart(Exception? error = null) =>
        new(MultipartUploadError.InvalidMultipart, "The multipart request is malformed.", error);

    private sealed class ReadState(
        IMultipartUploadStorage storage,
        MultipartUploadOptions options,
        ProgressState? progressState,
        Memory<byte> buffer)
    {
        private readonly List<UploadedMultipartFile> _files = [];
        private readonly List<MultipartFormField> _fields = [];
        private readonly List<string> _keys = [];
        private long[]? _fileSizes;

        public Task ProcessSectionAsync(
            MultipartSection section,
            CancellationToken token)
        {
            if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                || !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase)
                || HeaderUtilities.RemoveQuotes(disposition.Name).Value is not { Length: > 0 } name)
            {
                throw InvalidMultipart();
            }

            var isFile = disposition.FileNameStar.HasValue || disposition.FileName.HasValue;
            if (options.RequireFileSizeManifest && _fileSizes is null)
            {
                return ProcessManifestSectionAsync(section, name, isFile, token);
            }

            if (isFile)
            {
                return ProcessFileSectionAsync(section, disposition, name, token);
            }

            return ProcessFieldSectionAsync(section, name, token);
        }

        public async Task<MultipartUploadResult> CompleteAsync(CancellationToken token)
        {
            if (options.RequireFileSizeManifest && _fileSizes?.Length != _files.Count)
            {
                throw InvalidManifest();
            }

            if (progressState is not null)
            {
                await progressState.ReportAsync(MultipartUploadStage.Completed, token).ConfigureAwait(false);
            }

            return new MultipartUploadResult(_files.AsReadOnly(), _fields.AsReadOnly());
        }

        public async Task CleanupOnFailureAsync(Exception original)
        {
            List<Exception>? errors = null;
            for (var i = _keys.Count - 1; i >= 0; i--)
            {
                try
                {
                    await storage.DeleteAsync(_keys[i], CancellationToken.None).ConfigureAwait(false);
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
        }

        private async Task ProcessManifestSectionAsync(
            MultipartSection section,
            string name,
            bool isFile,
            CancellationToken token)
        {
            if (isFile || name != "__uploadFileSizes")
            {
                throw InvalidManifest();
            }

            var manifest = await ReadFieldAsync(section.Body, buffer, options.MaxFieldBytes, token)
                .ConfigureAwait(false);
            _fileSizes = ParseManifest(manifest, options);
            if (progressState is not null)
            {
                progressState.SetDeclaredFileBytes(_fileSizes.Sum());
                await progressState.ReportAsync(MultipartUploadStage.Started, token).ConfigureAwait(false);
            }
        }

        private async Task ProcessFileSectionAsync(
            MultipartSection section,
            ContentDispositionHeaderValue disposition,
            string name,
            CancellationToken token)
        {
            if (_files.Count == options.MaxFiles)
            {
                throw new MultipartUploadException(
                    MultipartUploadError.TooManyFiles,
                    "Too many file sections.");
            }

            if (_fileSizes is not null && _files.Count >= _fileSizes.Length)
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
            _keys.Add(target.StorageKey);
            var fileNumber = _files.Count + 1;
            var declaredSize = _fileSizes?[_files.Count];
            long length;
            await using (target.Stream.ConfigureAwait(false))
            {
                if (progressState is not null)
                {
                    await progressState.ReportFileAsync(fileNumber, 0, declaredSize, false, token)
                        .ConfigureAwait(false);
                }

                length = await CopyFileAsync(section.Body, target.Stream, fileNumber, declaredSize, token)
                    .ConfigureAwait(false);
            }

            if (declaredSize.HasValue && declaredSize != length)
            {
                throw InvalidManifest();
            }

            _files.Add(new UploadedMultipartFile(metadata, target.StorageKey, length));
            if (progressState is not null)
            {
                await progressState.ReportFileAsync(fileNumber, length, length, true, token)
                    .ConfigureAwait(false);
            }
        }

        private async Task ProcessFieldSectionAsync(
            MultipartSection section,
            string name,
            CancellationToken token)
        {
            if (_fileSizes is not null && name == "__uploadFileSizes")
            {
                throw InvalidManifest();
            }

            if (_fields.Count == options.MaxFields)
            {
                throw new MultipartUploadException(MultipartUploadError.TooManyFields, "Too many text fields.");
            }

            var value = await ReadFieldAsync(section.Body, buffer, options.MaxFieldBytes, token)
                .ConfigureAwait(false);
            _fields.Add(new MultipartFormField(name, value));
        }

        private async Task<long> CopyFileAsync(
            Stream body,
            Stream destination,
            int fileNumber,
            long? declaredSize,
            CancellationToken token)
        {
            var length = 0L;
            while (await ReadBodyAsync(body, buffer, token).ConfigureAwait(false) is > 0 and var read)
            {
                if (read > options.MaxFileBytes - length)
                {
                    throw new MultipartUploadException(
                        MultipartUploadError.FileTooLarge,
                        "A file section is too large.");
                }

                var block = buffer[..read];
                await destination.WriteAsync(block, token).ConfigureAwait(false);
                length += read;
                if (progressState is not null)
                {
                    await progressState.Written(read, fileNumber, length, declaredSize, token).ConfigureAwait(false);
                }
            }

            return length;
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
                    throw new MultipartUploadException(
                        MultipartUploadError.FieldTooLarge,
                        "A text field is too large.");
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
