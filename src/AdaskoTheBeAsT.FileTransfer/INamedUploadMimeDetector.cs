namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Optional capability interface allowing an <see cref="IUploadMimeDetector"/> to expose a stable display and telemetry name.</summary>
public interface INamedUploadMimeDetector : IUploadMimeDetector
{
    string DetectorName { get; }
}
