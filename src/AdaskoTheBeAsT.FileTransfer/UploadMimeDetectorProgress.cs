namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Progress of inspecting a single file with a named MIME detector.</summary>
public sealed record UploadMimeDetectorProgress(
    int FileNumber,
    string DetectorName,
    UploadMimeDetectorStatus Status,
    string? MimeType = null,
    string? Extension = null,
    bool? ExtensionMatchesMimeType = null,
    string? Error = null);
