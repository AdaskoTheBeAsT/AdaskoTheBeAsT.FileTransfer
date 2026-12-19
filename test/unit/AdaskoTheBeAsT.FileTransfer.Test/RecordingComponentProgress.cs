using System.Collections.Concurrent;

namespace AdaskoTheBeAsT.FileTransfer.Test;

internal sealed class RecordingComponentProgress :
    IUploadFileProgress,
    IUploadMimeDetectorProgress,
    IUploadScannerProgress,
    IUploadStorageProgress
{
    public ConcurrentQueue<UploadProgress> Batch { get; } = new();

    public ConcurrentQueue<UploadFileProgress> Files { get; } = new();

    public ConcurrentQueue<UploadMimeDetectorProgress> MimeDetectors { get; } = new();

    public ConcurrentQueue<UploadScannerProgress> Scanners { get; } = new();

    public ConcurrentQueue<UploadStorageTargetProgress> Targets { get; } = new();

    public ValueTask ReportAsync(
        UploadProgress progress,
        CancellationToken cancellationToken)
    {
        Batch.Enqueue(progress);
        return ValueTask.CompletedTask;
    }

    public ValueTask ReportFileAsync(
        UploadFileProgress progress,
        CancellationToken cancellationToken)
    {
        Files.Enqueue(progress);
        return ValueTask.CompletedTask;
    }

    public ValueTask ReportMimeDetectorAsync(
        UploadMimeDetectorProgress progress,
        CancellationToken cancellationToken)
    {
        MimeDetectors.Enqueue(progress);
        return ValueTask.CompletedTask;
    }

    public ValueTask ReportScannerAsync(
        UploadScannerProgress progress,
        CancellationToken cancellationToken)
    {
        Scanners.Enqueue(progress);
        return ValueTask.CompletedTask;
    }

    public ValueTask ReportStorageTargetAsync(
        UploadStorageTargetProgress progress,
        CancellationToken cancellationToken)
    {
        Targets.Enqueue(progress);
        return ValueTask.CompletedTask;
    }
}
