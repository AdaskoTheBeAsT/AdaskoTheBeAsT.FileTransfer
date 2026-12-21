namespace AdaskoTheBeAsT.FileTransfer.Test;

internal sealed class TargetProgressCaptureStorage : IUploadStorage
{
    public IStorageTargetProgress? CapturedProgress { get; private set; }

    public Task<StorageReceipt> StoreAsync(
        ValidatedUpload file,
        Stream source,
        CancellationToken cancellationToken) =>
        Task.FromResult(new StorageReceipt(file.Key));

    public Task<StorageReceipt> StoreAsync(
        ValidatedUpload file,
        Stream source,
        IProgress<long> progress,
        CancellationToken cancellationToken)
    {
        if (progress is IStorageTargetProgress targetProgress)
        {
            CapturedProgress = targetProgress;
            targetProgress.ReportTarget(
                new StorageTargetProgressUpdate(
                    "t1",
                    UploadStorageTargetStatus.InProgress,
                    Bytes: 1,
                    TotalBytes: file.Length,
                    AggregatedAverageBytes: 1));
        }

        return Task.FromResult(new StorageReceipt(file.Key));
    }

    public Task DeleteAsync(
        StorageReceipt receipt,
        CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
