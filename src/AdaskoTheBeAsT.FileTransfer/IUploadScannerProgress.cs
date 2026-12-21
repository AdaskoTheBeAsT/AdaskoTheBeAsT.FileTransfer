namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Optional extension of <see cref="IUploadProgress"/> for receiving per-malware-scanner progress updates.</summary>
public interface IUploadScannerProgress : IUploadProgress
{
    ValueTask ReportScannerAsync(
        UploadScannerProgress progress,
        CancellationToken cancellationToken);
}
