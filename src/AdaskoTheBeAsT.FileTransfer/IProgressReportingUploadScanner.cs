namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>
/// Optional extension of <see cref="IDetailedUploadScanner"/> that emits live per-scanner progress updates
/// while scanning a stream or staged file.
/// </summary>
public interface IProgressReportingUploadScanner : IDetailedUploadScanner
{
    Task<UploadScanResult> ScanDetailedAsync(
        Stream source,
        long length,
        Func<UploadScannerProgressUpdate, CancellationToken, ValueTask>? progressCallback,
        CancellationToken cancellationToken);

    Task<UploadScanResult> ScanStagedFileDetailedAsync(
        StagedScanFile file,
        Func<UploadScannerProgressUpdate, CancellationToken, ValueTask>? progressCallback,
        CancellationToken cancellationToken);
}
