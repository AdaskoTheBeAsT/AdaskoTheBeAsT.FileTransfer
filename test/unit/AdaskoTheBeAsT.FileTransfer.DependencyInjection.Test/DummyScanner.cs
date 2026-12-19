namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection.Test;

internal sealed class DummyScanner : IUploadScanner
{
    public long MaximumFileBytes => 1024 * 1024;

    public Task<ScanVerdict> ScanAsync(
        Stream source,
        long length,
        CancellationToken cancellationToken) =>
        Task.FromResult(ScanVerdict.Clean);
}
