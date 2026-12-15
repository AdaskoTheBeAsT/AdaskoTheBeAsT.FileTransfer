using System.Net;
using System.Net.Http.Headers;

namespace AdaskoTheBeAsT.FileTransfer.Internal;

/// <summary>
/// Shared streaming-download helpers (bounded range slicing, HTTP Range/Content-Range handling, and error mapping)
/// compiled into core and storage provider packages without expanding their public API surface.
/// </summary>
internal static class ProviderDownload
{
    public static DownloadContentRange ResolveRange(
        long totalLength,
        DownloadRange range)
    {
        range.Validate();
        if (totalLength <= 0 || range.From >= totalLength)
        {
            throw new DownloadFailedException(
                DownloadError.RangeNotSatisfiable,
                $"Requested byte range starting at {range.From} exceeds file length {totalLength}.",
                totalLength: totalLength);
        }

        var end = range.To.HasValue ? Math.Min(range.To.Value, totalLength - 1) : totalLength - 1;
        return new DownloadContentRange(range.From, end, totalLength);
    }

    public static void ApplyRangeAndIfMatch(
        HttpRequestMessage request,
        DownloadRequest download)
    {
        if (download.Range is { } range)
        {
            request.Headers.Range = new RangeHeaderValue(range.From, range.To);
        }

        if (!string.IsNullOrWhiteSpace(download.IfMatch))
        {
            request.Headers.TryAddWithoutValidation("If-Match", download.IfMatch);
        }
    }

    public static void ApplyRange(
        HttpRequestMessage request,
        DownloadRange? range)
    {
        if (range is { } value)
        {
            request.Headers.Range = new RangeHeaderValue(value.From, value.To);
        }
    }

    public static DownloadContentRange? ParseContentRange(ContentRangeHeaderValue? header)
    {
        if (header is null
            || !string.Equals(header.Unit, "bytes", StringComparison.OrdinalIgnoreCase)
            || !header.From.HasValue
            || !header.To.HasValue
            || !header.Length.HasValue)
        {
            return null;
        }

        return new DownloadContentRange(header.From.Value, header.To.Value, header.Length.Value);
    }

    public static DownloadContentRange? ParseContentRange(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !ContentRangeHeaderValue.TryParse(raw, out var parsed))
        {
            return null;
        }

        return ParseContentRange(parsed);
    }

    public static async Task<DownloadResult> FromHttpResponseAsync(
        HttpResponseMessage response,
        DownloadRange? requestedRange,
        bool supportsRange,
        CancellationToken cancellationToken,
        string? versionOverride = null,
        DateTimeOffset? lastModifiedOverride = null,
        long? lengthOverride = null)
    {
        try
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new DownloadFailedException(DownloadError.NotFound, "The requested file was not found.");
            }

            if (response.StatusCode == HttpStatusCode.PreconditionFailed)
            {
                throw new DownloadFailedException(
                    DownloadError.PreconditionFailed,
                    "The requested file version did not match the supplied If-Match precondition.");
            }

            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                var total = response.Content.Headers.ContentRange?.Length;
                throw new DownloadFailedException(
                    DownloadError.RangeNotSatisfiable,
                    "The requested byte range is not satisfiable.",
                    totalLength: total);
            }

            if (requestedRange.HasValue)
            {
                if (response.StatusCode != HttpStatusCode.PartialContent)
                {
                    if (response.IsSuccessStatusCode)
                    {
                        throw new DownloadFailedException(
                            DownloadError.UnsupportedRange,
                            "The storage endpoint did not return 206 Partial Content for the requested byte range.");
                    }

                    response.EnsureSuccessStatusCode();
                }
            }
            else if (response.StatusCode != HttpStatusCode.OK)
            {
                response.EnsureSuccessStatusCode();
            }

            var contentRange = response.StatusCode == HttpStatusCode.PartialContent
                ? ParseContentRange(response.Content.Headers.ContentRange)
                : null;
            var content = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var length = contentRange?.Length ?? response.Content.Headers.ContentLength ?? lengthOverride;
            var contentType = response.Content.Headers.ContentType?.MediaType;
            var version = versionOverride ?? response.Headers.ETag?.ToString();
            var lastModified = lastModifiedOverride ?? response.Content.Headers.LastModified;

            return new DownloadResult(
                content,
                new DownloadResultOptions
                {
                    Length = length,
                    ContentType = contentType,
                    Version = version,
                    LastModified = lastModified,
                    ContentRange = contentRange,
                    SupportsRange = supportsRange,
                    Dispose = response.Dispose,
                });
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }
}

/// <summary>Wraps a readable stream so callers can read at most <paramref name="remaining"/> bytes.</summary>
internal sealed class BoundedReadStream(
    Stream inner,
    long remaining,
    bool leaveOpen = false) : Stream
{
    private long _remaining = remaining >= 0
        ? remaining
        : throw new ArgumentOutOfRangeException(nameof(remaining));

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(
        byte[] buffer,
        int offset,
        int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        if (_remaining <= 0 || count == 0)
        {
            return 0;
        }

        var toRead = (int)Math.Min(count, _remaining);
        var read = inner.Read(buffer, offset, toRead);
        _remaining -= read;
        return read;
    }

    public override int Read(Span<byte> buffer)
    {
        if (_remaining <= 0 || buffer.Length == 0)
        {
            return 0;
        }

        var toRead = (int)Math.Min(buffer.Length, _remaining);
        var read = inner.Read(buffer[..toRead]);
        _remaining -= read;
        return read;
    }

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        if (_remaining <= 0 || buffer.Length == 0)
        {
            return 0;
        }

        var toRead = (int)Math.Min(buffer.Length, _remaining);
        var read = await inner.ReadAsync(buffer[..toRead], cancellationToken).ConfigureAwait(false);
        _remaining -= read;
        return read;
    }

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override void Flush() => throw new NotSupportedException();

    public override long Seek(
        long offset,
        SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(
        byte[] buffer,
        int offset,
        int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !leaveOpen)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!leaveOpen)
        {
            await inner.DisposeAsync().ConfigureAwait(false);
        }

        await base.DisposeAsync().ConfigureAwait(false);
    }
}
