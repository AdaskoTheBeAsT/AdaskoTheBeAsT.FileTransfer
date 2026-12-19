namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Progress of scanning a single file with a named malware scanner.</summary>
public sealed record UploadScannerProgress(
    int FileNumber,
    string ScannerName,
    UploadScannerStatus Status,
    ScanVerdict? Verdict = null,
    string? Detail = null,
    string? Error = null,
    double? DurationMilliseconds = null,
    string? RulesOrDatabaseVersion = null);
