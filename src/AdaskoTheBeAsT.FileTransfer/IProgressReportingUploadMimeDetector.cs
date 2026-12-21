namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>
/// Optional extension of <see cref="IUploadMimeDetector"/> that emits live per-detector progress updates
/// while inspecting a stream.
/// </summary>
public interface IProgressReportingUploadMimeDetector : IUploadMimeDetector
{
    ValueTask<UploadMimeDetectionResult> DetectResultAsync(
        Stream source,
        string? fileName,
        Func<UploadMimeDetectorProgressUpdate, CancellationToken, ValueTask>? progressCallback,
        CancellationToken cancellationToken = default);
}
