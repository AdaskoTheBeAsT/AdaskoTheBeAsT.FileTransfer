namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection.Test;

internal sealed class DummyMimeDetector : IUploadMimeDetector
{
    public ValueTask<string?> DetectAsync(
        Stream source,
        CancellationToken cancellationToken) =>
        ValueTask.FromResult<string?>("text/plain");
}
