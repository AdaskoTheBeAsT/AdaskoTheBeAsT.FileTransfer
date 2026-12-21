namespace AdaskoTheBeAsT.FileTransfer.Test;

internal sealed class MinimalUploadStorage(StorageReceipt storedReceipt) : IUploadStorage
{
    public Task<StorageReceipt> StoreAsync(
        ValidatedUpload file,
        Stream source,
        CancellationToken cancellationToken) =>
        Task.FromResult(storedReceipt);

    public Task DeleteAsync(
        StorageReceipt receipt,
        CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
