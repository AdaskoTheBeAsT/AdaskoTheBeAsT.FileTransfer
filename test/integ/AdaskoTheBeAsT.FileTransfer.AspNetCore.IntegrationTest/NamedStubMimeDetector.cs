namespace AdaskoTheBeAsT.FileTransfer.AspNetCore.IntegrationTest;

internal sealed class NamedStubMimeDetector(
    string detectorName,
    string mimeType,
    string extension) : INamedUploadMimeDetector
{
    public string DetectorName => detectorName;

    public ValueTask<string?> DetectAsync(
        Stream source,
        CancellationToken cancellationToken) =>
        ValueTask.FromResult<string?>(mimeType);

    public ValueTask<UploadMimeDetectionResult> DetectResultAsync(
        Stream source,
        string? fileName = null,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(
            new UploadMimeDetectionResult(mimeType, extension, ExtensionMatchesMimeType: true));
}
