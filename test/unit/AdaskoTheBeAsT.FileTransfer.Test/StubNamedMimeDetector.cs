namespace AdaskoTheBeAsT.FileTransfer.Test;

internal sealed class StubNamedMimeDetector(
    string detectorName,
    Func<Stream, string?, CancellationToken, ValueTask<UploadMimeDetectionResult>> detect) : INamedUploadMimeDetector
{
    public string DetectorName => detectorName;

    public async ValueTask<string?> DetectAsync(
        Stream source,
        CancellationToken cancellationToken) =>
        (await DetectResultAsync(source, null, cancellationToken).ConfigureAwait(false)).MimeType;

    public ValueTask<UploadMimeDetectionResult> DetectResultAsync(
        Stream source,
        string? fileName = null,
        CancellationToken cancellationToken = default) =>
        detect(source, fileName, cancellationToken);
}
