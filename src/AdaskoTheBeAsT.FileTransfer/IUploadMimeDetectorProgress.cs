namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Optional extension of <see cref="IUploadProgress"/> for receiving per-MIME-detector progress updates.</summary>
public interface IUploadMimeDetectorProgress : IUploadProgress
{
    ValueTask ReportMimeDetectorAsync(
        UploadMimeDetectorProgress progress,
        CancellationToken cancellationToken);
}
