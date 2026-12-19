namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Optional capability interface allowing an <see cref="IUploadScanner"/> to expose a stable display and telemetry name.</summary>
public interface INamedUploadScanner : IUploadScanner
{
    string ScannerName { get; }
}
