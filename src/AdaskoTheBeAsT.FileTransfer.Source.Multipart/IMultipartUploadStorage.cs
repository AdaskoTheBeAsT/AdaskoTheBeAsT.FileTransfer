namespace AdaskoTheBeAsT.FileTransfer.Source.Multipart;

public sealed record MultipartUploadDestination(
    string StorageKey,
    Stream Stream);

/// <summary>Allocates independent, deletable destinations for one or more concurrent uploads.</summary>
public interface IMultipartUploadStorage
{
    /// <summary>
    /// Creates a unique destination without trusting client metadata as a path or key.
    /// The reader owns and disposes the writable stream. If creation throws before returning,
    /// the storage implementation is responsible for cleaning up anything it allocated.
    /// </summary>
    ValueTask<MultipartUploadDestination> CreateAsync(
        MultipartFileMetadata metadata,
        CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a closed destination, including partially written files. It should be safe to
    /// call for an already missing destination. Failed requests are cleaned up without the request token.
    /// </summary>
    ValueTask DeleteAsync(
        string storageKey,
        CancellationToken cancellationToken);
}
