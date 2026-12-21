namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection.Test;

internal sealed class DummyDownloadStorage : IDownloadStorage
{
    public Task<DownloadResult> OpenReadAsync(
        DownloadRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new DownloadResult(new MemoryStream([1, 2, 3]), new DownloadResultOptions { Length = 3 }));
}
