namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

/// <summary>Populates the initial <see cref="UploadStage.Receiving"/> progress event with an optional known content length.</summary>
public sealed class UploadRequestProgress
    : IUploadFileProgress, IUploadMimeDetectorProgress, IUploadScannerProgress, IUploadStorageProgress
{
    private readonly IUploadProgress _sink;
    private readonly long? _contentLength;

    public UploadRequestProgress(
        IUploadProgress sink,
        long? contentLength)
    {
        ArgumentNullException.ThrowIfNull(sink);
        _sink = sink;
        _contentLength = contentLength;
    }

    public ValueTask ReportAsync(
        UploadProgress progress,
        CancellationToken cancellationToken) =>
        _sink.ReportAsync(
            progress is { Stage: UploadStage.Receiving, Bytes: null }
                ? progress with
                {
                    Bytes = 0,
                    TotalBytes = _contentLength
                }
                : progress,
            cancellationToken);

    public ValueTask ReportFileAsync(
        UploadFileProgress progress,
        CancellationToken cancellationToken) =>
        _sink is IUploadFileProgress files
            ? files.ReportFileAsync(progress, cancellationToken)
            : ValueTask.CompletedTask;

    public ValueTask ReportMimeDetectorAsync(
        UploadMimeDetectorProgress progress,
        CancellationToken cancellationToken) =>
        _sink is IUploadMimeDetectorProgress detector
            ? detector.ReportMimeDetectorAsync(progress, cancellationToken)
            : ValueTask.CompletedTask;

    public ValueTask ReportScannerAsync(
        UploadScannerProgress progress,
        CancellationToken cancellationToken) =>
        _sink is IUploadScannerProgress scanner
            ? scanner.ReportScannerAsync(progress, cancellationToken)
            : ValueTask.CompletedTask;

    public ValueTask ReportStorageTargetAsync(
        UploadStorageTargetProgress progress,
        CancellationToken cancellationToken) =>
        _sink is IUploadStorageProgress storage
            ? storage.ReportStorageTargetAsync(progress, cancellationToken)
            : ValueTask.CompletedTask;
}
