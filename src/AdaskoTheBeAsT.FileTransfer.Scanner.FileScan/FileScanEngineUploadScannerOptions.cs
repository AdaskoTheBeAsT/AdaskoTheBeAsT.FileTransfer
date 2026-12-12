using AdaskoTheBeAsT.FileScan.Abstractions;
using AdaskoTheBeAsT.FileScan.Contracts;

namespace AdaskoTheBeAsT.FileTransfer.Scanner.FileScan;

/// <summary>Configuration for <see cref="FileScanEngineUploadScanner"/>.</summary>
public sealed class FileScanEngineUploadScannerOptions
{
    /// <summary>
    /// Optional upper bound on accepted file sizes in bytes. When specified, the effective
    /// <see cref="IUploadScanner.MaximumFileBytes"/> is <c>min(engine.MaximumFileBytes, MaximumFileBytes)</c>.
    /// When omitted, the wrapped <see cref="IScanEngine.MaximumFileBytes"/> (capped at
    /// <see cref="UploadLimits.MaximumFileBytes"/>) is used.
    /// </summary>
    public long? MaximumFileBytes { get; init; }

    /// <summary>Deadline for scanning a single payload through the <see cref="IScanEngine"/>.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Optional per-scan engine options forwarded to <see cref="IScanEngine"/>.</summary>
    public ScanEngineOptions? ScanOptions { get; init; }

    /// <summary>
    /// When <see langword="true"/> (default), <see cref="IStagedUploadScanner.ScanStagedFileAsync"/> invokes
    /// <see cref="IScanEngine.ScanLocalFileAsync"/> so engines supporting trusted local file paths (such as
    /// ClamAV <c>:ro</c> sidecar mounts, native YARA-X mmap, or <c>CompositeScanEngine</c> shared file handles)
    /// avoid redundant copying or streaming.
    /// </summary>
    public bool UseLocalFileFastPath { get; init; } = true;
}
