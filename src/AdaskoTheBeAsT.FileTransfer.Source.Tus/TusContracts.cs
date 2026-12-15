namespace AdaskoTheBeAsT.FileTransfer.Source.Tus;

/// <summary>Metadata and current offset of an active resumable Tus upload session.</summary>
public sealed record TusUploadSession(
    string Id,
    string OwnerId,
    string FileName,
    string FieldName,
    long UploadLength,
    long UploadOffset,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    IReadOnlyList<UploadField> Fields,
    Guid? OperationId = null);

/// <summary>Parameters required to allocate a new Tus upload session.</summary>
public sealed record TusCreateSessionRequest(
    string OwnerId,
    string FileName,
    string FieldName,
    long UploadLength,
    TimeSpan Expiration,
    IReadOnlyList<UploadField> Fields,
    Guid? OperationId = null);

/// <summary>Parsed <c>Upload-Checksum</c> header value.</summary>
public sealed class TusChecksum
{
    private readonly byte[] _expectedDigest;

    public TusChecksum(
        string algorithm,
        byte[] expectedDigest)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(algorithm);
        ArgumentNullException.ThrowIfNull(expectedDigest);
        if (expectedDigest.Length == 0)
        {
            throw new ArgumentException("Checksum digest must not be empty.", nameof(expectedDigest));
        }

        Algorithm = algorithm;
        _expectedDigest = (byte[])expectedDigest.Clone();
    }

    public string Algorithm { get; }

    public ReadOnlySpan<byte> ExpectedDigest => _expectedDigest;
}

/// <summary>Outcome of attempting to append a chunk to a Tus upload session.</summary>
public enum TusAppendStatus
{
    /// <summary>Bytes were written and committed at <see cref="TusAppendResult.NewOffset"/>.</summary>
    Appended,

    /// <summary>The upload session does not exist or has expired.</summary>
    NotFound,

    /// <summary>The caller does not own the upload session.</summary>
    Forbidden,

    /// <summary>The supplied <c>Upload-Offset</c> did not match the session offset or another PATCH is active.</summary>
    OffsetConflict,

    /// <summary>The chunk digest did not match the supplied <c>Upload-Checksum</c>.</summary>
    ChecksumMismatch,
}

/// <summary>Parameters required to append a chunk to a Tus upload session.</summary>
public sealed record TusAppendRequest(
    string Id,
    string OwnerId,
    long ExpectedOffset,
    Stream Content,
    long? ContentLength = null,
    TusChecksum? Checksum = null,
    IProgress<long>? Progress = null);

/// <summary>Result returned by <see cref="ITusUploadStore.AppendAsync"/>.</summary>
public sealed record TusAppendResult(
    TusAppendStatus Status,
    long NewOffset = 0,
    TusUploadSession? Session = null);

/// <summary>Stores resumable Tus upload sessions and partial byte streams until final validation.</summary>
public interface ITusUploadStore
{
    /// <summary>Allocates a new resumable upload session owned by <see cref="TusCreateSessionRequest.OwnerId"/>.</summary>
    Task<TusUploadSession> CreateAsync(
        TusCreateSessionRequest request,
        CancellationToken cancellationToken);

    /// <summary>Loads an existing non-expired upload session by ID, or returns <see langword="null"/>.</summary>
    Task<TusUploadSession?> GetAsync(
        string id,
        CancellationToken cancellationToken);

    /// <summary>Appends bytes at <see cref="TusAppendRequest.ExpectedOffset"/> for <see cref="TusAppendRequest.OwnerId"/>.</summary>
    Task<TusAppendResult> AppendAsync(
        TusAppendRequest request,
        CancellationToken cancellationToken);

    /// <summary>Opens a read-only seekable stream over the completed session bytes for validation.</summary>
    Task<Stream> OpenReadAsync(
        string id,
        string ownerId,
        CancellationToken cancellationToken);

    /// <summary>Deletes an upload session and its staged partial file.</summary>
    Task DeleteAsync(
        string id,
        CancellationToken cancellationToken);

    /// <summary>Deletes all expired upload sessions and returns the count removed.</summary>
    Task<int> RemoveExpiredAsync(CancellationToken cancellationToken);
}
