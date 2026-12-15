using System.Buffers;

namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>An inclusive byte range request (RFC 9110) for partial streaming downloads.</summary>
/// <param name="From">Zero-based inclusive start byte offset.</param>
/// <param name="To">Optional zero-based inclusive end byte offset. Null reads through the end of the file.</param>
public readonly record struct DownloadRange(
    long From,
    long? To = null)
{
    /// <summary>Gets the exact byte length of the range when <see cref="To"/> is specified; otherwise null.</summary>
    public long? Length => To.HasValue ? checked(To.Value - From + 1) : null;

    /// <summary>Validates that offsets are non-negative and <see cref="To"/> is not before <see cref="From"/>.</summary>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(From);
        if (To.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(To.Value, From);
        }
    }
}

/// <summary>Describes an inclusive byte range returned by storage alongside the complete file length.</summary>
public readonly record struct DownloadContentRange(
    long From,
    long To,
    long TotalLength)
{
    /// <summary>Gets the number of bytes in this partial range.</summary>
    public long Length => checked(To - From + 1);
}

/// <summary>Parameters for opening a streaming download from storage.</summary>
/// <param name="Id">The storage identifier returned in <see cref="StorageReceipt.Id"/>.</param>
/// <param name="Range">Optional inclusive byte range to stream.</param>
/// <param name="IfMatch">Optional version/ETag precondition that must match the stored object.</param>
public sealed record DownloadRequest(
    string Id,
    DownloadRange? Range = null,
    string? IfMatch = null)
{
    /// <summary>
    /// Optional per-target receipts from a composite upload so failover downloads can resolve each backend's
    /// native identifier and version.
    /// </summary>
    public IReadOnlyList<StorageTargetReceipt>? Targets { get; init; }

    /// <summary>
    /// When <see langword="true"/> and <see cref="Targets"/> contains a matching target receipt,
    /// enforces that target's recorded version as the <c>If-Match</c> precondition.
    /// </summary>
    public bool MatchTargetVersion { get; init; }

    /// <summary>Validates request parameters before contacting storage.</summary>
    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Id);
        Range?.Validate();
        if (IfMatch is not null
            && (string.IsNullOrWhiteSpace(IfMatch) || IfMatch.Contains('\r') || IfMatch.Contains('\n')))
        {
            throw new ArgumentException(
                "ETag precondition must be non-empty and cannot contain line breaks.",
                nameof(IfMatch));
        }
    }
}

/// <summary>Typed download failure categories mapped by HTTP/gRPC endpoints without leaking internal storage errors.</summary>
public enum DownloadError
{
    InvalidRequest,
    NotFound,
    PreconditionFailed,
    RangeNotSatisfiable,
    UnsupportedRange,
    Unavailable,
}

/// <summary>Represents a structured download failure from a storage backend.</summary>
public sealed class DownloadFailedException(
    DownloadError error,
    string message,
    Exception? innerException = null,
    long? totalLength = null)
    : Exception(message, innerException)
{
    /// <summary>Gets the categorized download error.</summary>
    public DownloadError Error { get; } = error;

    /// <summary>Gets the complete stored file length when known (for example, to emit HTTP 416 <c>Content-Range</c>).</summary>
    public long? TotalLength { get; } = totalLength;
}

/// <summary>Metadata captured after streaming a download to a destination stream.</summary>
public sealed record DownloadMetadata(
    long? Length,
    string? ContentType,
    string? Version,
    DateTimeOffset? LastModified,
    DownloadContentRange? ContentRange,
    bool SupportsRange,
    long BytesCopied);

/// <summary>Optional metadata and cleanup callbacks for constructing a <see cref="DownloadResult"/>.</summary>
public sealed record DownloadResultOptions
{
    /// <summary>Gets the number of bytes in the download content stream, if known.</summary>
    public long? Length { get; init; }

    /// <summary>Gets the stored content MIME type, if reported by storage.</summary>
    public string? ContentType { get; init; }

    /// <summary>Gets the storage version or ETag, if reported by storage.</summary>
    public string? Version { get; init; }

    /// <summary>Gets the last-modified timestamp, if reported by storage.</summary>
    public DateTimeOffset? LastModified { get; init; }

    /// <summary>Gets the resolved byte range when storage satisfied a partial range request.</summary>
    public DownloadContentRange? ContentRange { get; init; }

    /// <summary>Gets whether this storage backend supports byte-range requests.</summary>
    public bool SupportsRange { get; init; }

    /// <summary>Gets an optional asynchronous cleanup callback invoked when the result is disposed.</summary>
    public Func<ValueTask>? DisposeAsync { get; init; }

    /// <summary>Gets an optional synchronous cleanup callback invoked when the result is disposed.</summary>
    public Action? Dispose { get; init; }
}

/// <summary>
/// Owns a live download <see cref="Stream"/> and its underlying transport or SDK resources (HTTP response, SSH/FTP/SMB
/// session, file stream, etc.). Always dispose with <c>await using</c> when finished reading.
/// </summary>
public sealed class DownloadResult : IAsyncDisposable, IDisposable
{
    private readonly Func<ValueTask>? _disposeAsync;
    private readonly Action? _dispose;
    private int _disposed;

    public DownloadResult(
        Stream content,
        long? length = null,
        string? contentType = null,
        string? version = null,
        DateTimeOffset? lastModified = null,
        DownloadContentRange? contentRange = null,
        bool supportsRange = false)
        : this(
            content,
            new DownloadResultOptions
            {
                Length = length,
                ContentType = contentType,
                Version = version,
                LastModified = lastModified,
                ContentRange = contentRange,
                SupportsRange = supportsRange,
            })
    {
    }

    public DownloadResult(
        Stream content,
        DownloadResultOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Content = content ?? throw new ArgumentNullException(nameof(content));
        if (!content.CanRead)
        {
            throw new ArgumentException("Download content stream must be readable.", nameof(content));
        }

        if (options.Length is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Download length cannot be negative.");
        }

        Length = options.Length;
        ContentType = string.IsNullOrWhiteSpace(options.ContentType) ? null : options.ContentType;
        Version = string.IsNullOrWhiteSpace(options.Version) ? null : options.Version;
        LastModified = options.LastModified;
        ContentRange = options.ContentRange;
        SupportsRange = options.SupportsRange;
        _disposeAsync = options.DisposeAsync;
        _dispose = options.Dispose;
    }

    /// <summary>Gets the readable stream of file bytes.</summary>
    public Stream Content { get; }

    /// <summary>Gets the number of bytes in <see cref="Content"/> (the range length for partial responses), if known.</summary>
    public long? Length { get; }

    /// <summary>Gets the stored content MIME type, if reported by storage.</summary>
    public string? ContentType { get; }

    /// <summary>Gets the storage version / ETag / generation / revision, if reported by storage.</summary>
    public string? Version { get; }

    /// <summary>Gets the last-modified timestamp, if reported by storage.</summary>
    public DateTimeOffset? LastModified { get; }

    /// <summary>Gets the resolved byte range when storage satisfied a partial range request.</summary>
    public DownloadContentRange? ContentRange { get; }

    /// <summary>Gets whether this storage backend supports byte-range requests (<c>Accept-Ranges: bytes</c>).</summary>
    public bool SupportsRange { get; }

    /// <summary>Gets whether this result represents a partial byte range response.</summary>
    public bool IsPartial => ContentRange.HasValue;

    /// <summary>Gets the name of the storage target that served this download when opened via composite failover storage.</summary>
    public string? TargetName { get; internal set; }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await Content.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            if (_disposeAsync is not null)
            {
                await _disposeAsync().ConfigureAwait(false);
            }
            else
            {
                _dispose?.Invoke();
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            Content.Dispose();
        }
        finally
        {
            if (_dispose is not null)
            {
                _dispose();
            }
            else if (_disposeAsync is not null)
            {
                _disposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
    }
}

/// <summary>Streams previously stored files out of a storage backend without buffering them into memory.</summary>
public interface IDownloadStorage
{
    /// <summary>
    /// Opens a live streaming download for <paramref name="request"/>.
    /// The caller owns the returned <see cref="DownloadResult"/> and must dispose it after reading.
    /// </summary>
    Task<DownloadResult> OpenReadAsync(
        DownloadRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Streams a stored file directly into <paramref name="destination"/>, optionally reporting cumulative bytes copied.</summary>
    async Task<DownloadMetadata> DownloadToAsync(
        DownloadRequest request,
        Stream destination,
        IProgress<long>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite)
        {
            throw new ArgumentException("Destination stream must be writable.", nameof(destination));
        }

        var result = await OpenReadAsync(request, cancellationToken).ConfigureAwait(false);
        await using (result.ConfigureAwait(false))
        {
            var copied = await DownloadStreamCopy.CopyAsync(result.Content, destination, progress, cancellationToken)
                .ConfigureAwait(false);
            return new DownloadMetadata(
                result.Length,
                result.ContentType,
                result.Version,
                result.LastModified,
                result.ContentRange,
                result.SupportsRange,
                copied);
        }
    }
}

/// <summary>Convenience overloads for <see cref="IDownloadStorage"/>.</summary>
public static class DownloadStorageExtensions
{
    /// <summary>Opens a streaming download by storage identifier.</summary>
    public static Task<DownloadResult> OpenReadAsync(
        this IDownloadStorage storage,
        string id,
        DownloadRange? range = null,
        string? ifMatch = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storage);
        return storage.OpenReadAsync(new DownloadRequest(id, range, ifMatch), cancellationToken);
    }

    /// <summary>Opens a streaming download from a <see cref="StorageReceipt"/>, optionally enforcing its version precondition.</summary>
    public static Task<DownloadResult> OpenReadAsync(
        this IDownloadStorage storage,
        StorageReceipt receipt,
        DownloadRange? range = null,
        bool matchVersion = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(receipt);
        return storage.OpenReadAsync(
            new DownloadRequest(receipt.Id, range, matchVersion ? receipt.Version : null)
            {
                Targets = receipt.Targets,
                MatchTargetVersion = matchVersion,
            },
            cancellationToken);
    }

    /// <summary>Streams a stored file by identifier directly into <paramref name="destination"/>.</summary>
    public static Task<DownloadMetadata> DownloadToAsync(
        this IDownloadStorage storage,
        string id,
        Stream destination,
        DownloadRange? range = null,
        IProgress<long>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storage);
        return storage.DownloadToAsync(new DownloadRequest(id, range), destination, progress, cancellationToken);
    }
}

internal static class DownloadStreamCopy
{
    public const int DefaultBufferSize = 64 * 1024;

    public static async Task<long> CopyAsync(
        Stream source,
        Stream destination,
        IProgress<long>? progress,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(DefaultBufferSize);
        try
        {
            long copied = 0;
            while (await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false) is > 0
                   and var count)
            {
                await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                copied += count;
                progress?.Report(copied);
            }

            return copied;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }
}
