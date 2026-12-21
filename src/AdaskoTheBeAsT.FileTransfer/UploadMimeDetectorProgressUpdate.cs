namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Per-detector MIME inspection progress update emitted by an <see cref="IProgressReportingUploadMimeDetector"/>.</summary>
public sealed record UploadMimeDetectorProgressUpdate(
    string DetectorName,
    UploadMimeDetectorStatus Status,
    string? MimeType = null,
    string? Extension = null,
    bool? ExtensionMatchesMimeType = null,
    string? Error = null);
