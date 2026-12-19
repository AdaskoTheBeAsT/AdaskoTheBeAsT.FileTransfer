namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Per-scanner progress update emitted by an <see cref="IProgressReportingUploadScanner"/>.</summary>
public sealed record UploadScannerProgressUpdate(
    string ScannerName,
    UploadScannerStatus Status,
    ScanVerdict? Verdict = null,
    string? Detail = null,
    string? Error = null,
    double? DurationMilliseconds = null,
    string? RulesOrDatabaseVersion = null);
