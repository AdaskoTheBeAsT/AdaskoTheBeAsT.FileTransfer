namespace AdaskoTheBeAsT.FileTransfer.AspNetCore.Test;

internal sealed class FullProgressSink
    : IUploadFileProgress, IUploadMimeDetectorProgress, IUploadScannerProgress, IUploadStorageProgress
{
    public List<UploadProgress> Progresses { get; } = [];
    public List<UploadFileProgress> Files { get; } = [];
    public List<UploadMimeDetectorProgress> MimeDetectors { get; } = [];
    public List<UploadScannerProgress> Scanners { get; } = [];
    public List<UploadStorageTargetProgress> StorageTargets { get; } = [];

    public ValueTask ReportAsync(
        UploadProgress progress,
        CancellationToken cancellationToken)
    {
        Progresses.Add(progress);
        return ValueTask.CompletedTask;
    }

    public ValueTask ReportFileAsync(
        UploadFileProgress progress,
        CancellationToken cancellationToken)
    {
        Files.Add(progress);
        return ValueTask.CompletedTask;
    }

    public ValueTask ReportMimeDetectorAsync(
        UploadMimeDetectorProgress progress,
        CancellationToken cancellationToken)
    {
        MimeDetectors.Add(progress);
        return ValueTask.CompletedTask;
    }

    public ValueTask ReportScannerAsync(
        UploadScannerProgress progress,
        CancellationToken cancellationToken)
    {
        Scanners.Add(progress);
        return ValueTask.CompletedTask;
    }

    public ValueTask ReportStorageTargetAsync(
        UploadStorageTargetProgress progress,
        CancellationToken cancellationToken)
    {
        StorageTargets.Add(progress);
        return ValueTask.CompletedTask;
    }
}
