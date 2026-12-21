using System.Collections.Concurrent;

namespace AdaskoTheBeAsT.FileTransfer.AsyncScan.Test;

internal sealed class RecordingAsyncScanProgress : IUploadScannerProgress
{
    public ConcurrentQueue<UploadProgress> Batch { get; } = new();

    public ConcurrentQueue<UploadScannerProgress> Scanners { get; } = new();

    public ValueTask ReportAsync(
        UploadProgress progress,
        CancellationToken cancellationToken)
    {
        Batch.Enqueue(progress);
        return ValueTask.CompletedTask;
    }

    public ValueTask ReportScannerAsync(
        UploadScannerProgress progress,
        CancellationToken cancellationToken)
    {
        Scanners.Enqueue(progress);
        return ValueTask.CompletedTask;
    }
}
