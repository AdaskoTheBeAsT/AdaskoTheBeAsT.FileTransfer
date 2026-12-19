namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection.Test;

internal sealed class DummyUploadStorage : IUploadStorage
{
    public Task<StorageReceipt> StoreAsync(
        ValidatedUpload file,
        Stream source,
        CancellationToken cancellationToken) =>
        Task.FromResult(new StorageReceipt("dummy-up"));

    public Task DeleteAsync(
        StorageReceipt receipt,
        CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
