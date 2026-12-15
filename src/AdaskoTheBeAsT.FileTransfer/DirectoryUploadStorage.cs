using System.Buffers;

namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Creates files atomically in a private, application-owned directory.</summary>
public sealed class DirectoryUploadStorage(string directory) : IUploadStorage
{
    private readonly string _directory = Path.GetFullPath(directory);

    public Task<StorageReceipt> StoreAsync(
        ValidatedUpload file,
        Stream source,
        CancellationToken cancellationToken) =>
        StoreCoreAsync(file, source, null, cancellationToken);

    public Task<StorageReceipt> StoreAsync(
        ValidatedUpload file,
        Stream source,
        IProgress<long> progress,
        CancellationToken cancellationToken) =>
        StoreCoreAsync(file, source, progress, cancellationToken);

    private async Task<StorageReceipt> StoreCoreAsync(
        ValidatedUpload file,
        Stream source,
        IProgress<long>? progress,
        CancellationToken cancellationToken)
    {
        var path = GetPath(file.Key);
        Directory.CreateDirectory(_directory);
        var partial = path + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            await using (var destination = new FileStream(
                             partial,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             64 * 1024,
                             FileOptions.Asynchronous))
            {
                if (progress is null)
                {
                    await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await CopyWithProgressAsync(source, destination, progress, cancellationToken).ConfigureAwait(false);
                }

                if (destination.Length != file.Length)
                {
                    throw new InvalidDataException("Stored length did not match the validated file.");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(partial, path, overwrite: false);
            return new StorageReceipt(file.Key);
        }
        catch
        {
            File.Delete(partial);
            throw;
        }
    }

    private static async Task CopyWithProgressAsync(
        Stream source,
        Stream destination,
        IProgress<long> progress,
        CancellationToken token)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            long written = 0;
            while (await source.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false) is > 0 and var count)
            {
                await destination.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                written += count;
                progress.Report(written);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    public Task DeleteAsync(
        StorageReceipt receipt,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            File.Delete(GetPath(receipt.Id));
        }
        catch (DirectoryNotFoundException)
        {
            // Target directory does not exist, so the file is already absent.
        }

        return Task.CompletedTask;
    }

    private string GetPath(string key)
    {
        if (!Guid.TryParseExact(key, "N", out var parsed) || parsed.ToString("N") != key)
        {
            throw new ArgumentException("Expected a server-generated upload key.", nameof(key));
        }

        return Path.Combine(_directory, key);
    }
}
