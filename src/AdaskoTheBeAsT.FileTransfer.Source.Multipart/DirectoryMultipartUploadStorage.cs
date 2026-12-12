namespace AdaskoTheBeAsT.FileTransfer.Source.Multipart;

/// <summary>Stores uploads under random names in a trusted directory outside the web root.</summary>
public sealed class DirectoryMultipartUploadStorage : IMultipartUploadStorage
{
    private readonly string _directory;

    public DirectoryMultipartUploadStorage(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = Path.GetFullPath(directory);
    }

    public ValueTask<MultipartUploadDestination> CreateAsync(
        MultipartFileMetadata metadata,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(_directory);

        var key = Guid.NewGuid().ToString("N");
        var stream = new FileStream(
            Path.Combine(_directory, key),
            new FileStreamOptions
            {
                Access = FileAccess.Write,
                Mode = FileMode.CreateNew,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
            });

        return ValueTask.FromResult(new MultipartUploadDestination(key, stream));
    }

    public ValueTask DeleteAsync(
        string storageKey,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Guid.TryParseExact(storageKey, "N", out var key)
            || !string.Equals(storageKey, key.ToString("N"), StringComparison.Ordinal))
        {
            throw new ArgumentException("Invalid storage key.", nameof(storageKey));
        }

        try
        {
            File.Delete(Path.Combine(_directory, storageKey));
        }
        catch (DirectoryNotFoundException)
        {
            // The destination no longer exists.
        }

        return ValueTask.CompletedTask;
    }
}
