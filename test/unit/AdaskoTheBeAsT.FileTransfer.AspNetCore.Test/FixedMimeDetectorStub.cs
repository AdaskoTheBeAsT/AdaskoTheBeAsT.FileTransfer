namespace AdaskoTheBeAsT.FileTransfer.AspNetCore.Test;

internal sealed class FixedMimeDetectorStub(string mimeType) : IUploadMimeDetector
{
    public ValueTask<string?> DetectAsync(
        Stream source,
        CancellationToken cancellationToken) =>
        ValueTask.FromResult<string?>(mimeType);
}
