namespace UploadApi.IntegrationTest;

internal sealed class HostDisposalTracker : IDisposable
{
    private readonly HostDisposalSignal _disposed;

    public HostDisposalTracker(HostDisposalSignal disposed)
    {
        ArgumentNullException.ThrowIfNull(disposed);
        _disposed = disposed;
    }

    public void Dispose() => _disposed.Signal();
}
