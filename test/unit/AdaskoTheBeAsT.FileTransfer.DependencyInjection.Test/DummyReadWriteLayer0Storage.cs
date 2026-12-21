using AdaskoTheBeAsT.Storage.Abstractions;

namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection.Test;

internal sealed class DummyReadWriteLayer0Storage : IWriteStorage, IReadStorage
{
    public string StoreName => "dummy-l0";

    public string ProviderName => "dummy";

    public Task<StorageObjectMetadata> GetMetadataAsync(
        string objectKey,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new StorageObjectMetadata(StoreName, objectKey, 2, "application/octet-stream", "v1"));

    public Task<StorageWriteReceipt> WriteAsync(
        StorageWriteRequest request,
        Stream source,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new StorageWriteReceipt(request.ObjectKey, "v1"));

    public Task<StorageWriteReceipt> WriteAsync(
        StorageWriteRequest request,
        Stream source,
        IProgress<long> progress,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new StorageWriteReceipt(request.ObjectKey, "v1"));

    public Task DeleteAsync(
        StorageWriteReceipt receipt,
        CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task<StorageReadResult> OpenReadAsync(
        StorageReadRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new StorageReadResult(new MemoryStream([1, 2]), 2, "application/octet-stream"));
}
