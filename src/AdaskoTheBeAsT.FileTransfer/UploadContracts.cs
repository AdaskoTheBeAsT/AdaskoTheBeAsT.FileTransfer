using System.Text.Json.Serialization;

namespace AdaskoTheBeAsT.FileTransfer;

public sealed record UploadLimits
{
    public const long MaximumFileBytes = 2L * 1024 * 1024 * 1024;

    public long MaxFileBytes { get; init; } = MaximumFileBytes;
    public long MaxBatchBytes { get; init; } = MaximumFileBytes;
    public int MaxFiles { get; init; } = 16;
    public int MaxFields { get; init; } = 32;
    public int MaxFieldBytes { get; init; } = 16 * 1024;
    public long MaxRequestBytes => checked(MaxBatchBytes + 1024 * 1024);

    public static UploadLimits Buffered { get; } = new()
    {
        MaxFileBytes = 32 * 1024 * 1024,
        MaxBatchBytes = 64 * 1024 * 1024,
    };

    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxBatchBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxBatchBytes, long.MaxValue - 1024 * 1024);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxFileBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxFileBytes, MaximumFileBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxFileBytes, MaxBatchBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxFiles);
        ArgumentOutOfRangeException.ThrowIfNegative(MaxFields);
        ArgumentOutOfRangeException.ThrowIfNegative(MaxFieldBytes);
    }
}

public enum UploadStage
{
    Receiving,
    CheckingMime,
    Scanning,
    Storing,
    Completed,
    Rejected,
    Failed,
    Canceled,
    PendingScan,
    Promoting,
}

public enum UploadFileStageStatus { InProgress, Completed }

public enum UploadStorageTargetStatus { InProgress, Completed, Failed }

public enum UploadError
{
    InvalidUpload, UnsupportedMediaType, TooLarge, MimeNotAllowed, Malware, ScanIncomplete, ScannerUnavailable, Busy
}

public enum ScanVerdict { Clean, Infected, Incomplete, Unavailable }

public sealed record UploadProgress(
    UploadStage Stage,
    int? FileNumber = null,
    long? Bytes = null,
    long? TotalBytes = null)
{
    /// <summary>Whole percent for stages with a known byte count and total; otherwise null.</summary>
    public int? Percentage => CalculatePercentage(Bytes, TotalBytes);

    internal static int? CalculatePercentage(
        long? byteCount,
        long? totalBytes) =>
        byteCount is >= 0 and var bytes && totalBytes is > 0 and var total && bytes <= total
            ? (int)((Int128)bytes * 100 / total)
            : null;
}

/// <summary>Progress of a single stage for a one-based file number. Completion is not a batch result.</summary>
public sealed record UploadFileProgress(
    int FileNumber,
    UploadStage Stage,
    UploadFileStageStatus Status,
    long? Bytes = null,
    long? TotalBytes = null)
{
    public int? Percentage => UploadProgress.CalculatePercentage(Bytes, TotalBytes);
}

/// <summary>Progress of storing a single file to a named storage target, alongside the aggregated average across targets.</summary>
public sealed record UploadStorageTargetProgress(
    int FileNumber,
    string TargetName,
    UploadStorageTargetStatus Status,
    long? Bytes = null,
    long? TotalBytes = null,
    long? AggregatedAverageBytes = null,
    string? Error = null)
{
    public int? Percentage => UploadProgress.CalculatePercentage(Bytes, TotalBytes);

    public int? AggregatedAveragePercentage => UploadProgress.CalculatePercentage(AggregatedAverageBytes, TotalBytes);
}

/// <summary>Per-target storage transfer progress emitted alongside the aggregated average byte count.</summary>
public sealed record StorageTargetProgressUpdate(
    string TargetName,
    UploadStorageTargetStatus Status,
    long Bytes,
    long TotalBytes,
    long AggregatedAverageBytes,
    string? Error = null)
{
    public int? Percentage => UploadProgress.CalculatePercentage(Bytes, TotalBytes);

    public int? AggregatedAveragePercentage => UploadProgress.CalculatePercentage(AggregatedAverageBytes, TotalBytes);
}

public sealed record IncomingUpload(
    string FieldName,
    string FileName);

public sealed record UploadField(
    string Name,
    string Value);

public sealed record ValidatedUpload(
    string Key,
    IncomingUpload Original,
    string MimeType,
    long Length,
    string? Extension = null,
    bool? ExtensionMatchesMimeType = null,
    string? Sha256 = null)
{
    /// <summary>Per-detector MIME inspection outcomes recorded during validation.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<UploadMimeDetectorOutcome>? MimeDetectors { get; init; }

    /// <summary>Structured scan findings and engine metadata when the configured scanner implements <see cref="IDetailedUploadScanner"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UploadScanResult? ScanResult { get; init; }
}

/// <summary>Per-target outcome recorded when storing a file via a composite storage target.</summary>
public sealed record StorageTargetReceipt(
    string TargetName,
    bool Succeeded,
    StorageReceipt? Receipt = null,
    string? Error = null);

public sealed record StorageReceipt(
    string Id,
    string? Version = null)
{
    /// <summary>Per-target outcomes when stored via a composite storage target; null for single-target storage.</summary>
    public IReadOnlyList<StorageTargetReceipt>? Targets { get; init; }

    /// <summary>Returns the confirmed receipt for a named target when stored via composite storage; otherwise null.</summary>
    public StorageReceipt? GetTargetReceipt(string targetName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetName);
        if (Targets is null)
        {
            return null;
        }

        for (var i = 0; i < Targets.Count; i++)
        {
            if (Targets[i].Succeeded && string.Equals(Targets[i].TargetName, targetName, StringComparison.Ordinal))
            {
                return Targets[i].Receipt;
            }
        }

        return null;
    }
}

public sealed record StoredUpload(
    ValidatedUpload File,
    StorageReceipt Storage);

public sealed record UploadBatchResult(
    IReadOnlyList<StoredUpload> Files,
    IReadOnlyList<UploadField> Fields);

public sealed class UploadRejectedException(
    UploadError error,
    string message,
    Exception? innerException = null)
    : Exception(message, innerException)
{
    public UploadError Error { get; } = error;

    /// <summary>Per-detector MIME inspection outcomes when rejection originated from MIME validation.</summary>
    public IReadOnlyList<UploadMimeDetectorOutcome>? MimeDetectors { get; init; }

    /// <summary>Structured scan findings when rejection originated from an <see cref="IDetailedUploadScanner"/>.</summary>
    public UploadScanResult? ScanResult { get; init; }
}

/// <summary>Metadata describing a private staged upload file eligible for zero-copy local or sidecar scanning.</summary>
public sealed record StagedScanFile(
    string Key,
    string FullPath,
    string RelativePath,
    long Length,
    string? Sha256Hex = null);

public interface IUploadScanner
{
    long MaximumFileBytes { get; }

    /// <summary>Scans exactly <paramref name="length"/> bytes. Do not dispose the source.</summary>
    Task<ScanVerdict> ScanAsync(
        Stream source,
        long length,
        CancellationToken cancellationToken);
}

/// <summary>
/// Optional extension of <see cref="IUploadScanner"/> for scanners that can inspect a private staged file directly
/// (for example via a read-only sidecar mount using ClamAV <c>zSCAN</c> or FileScan <c>ScanReference</c>).
/// </summary>
public interface IStagedUploadScanner : IUploadScanner
{
    /// <summary>Scans the staged file at <see cref="StagedScanFile.FullPath"/> / <see cref="StagedScanFile.RelativePath"/>.</summary>
    Task<ScanVerdict> ScanStagedFileAsync(
        StagedScanFile file,
        CancellationToken cancellationToken);
}

public interface IUploadStorage
{
    /// <summary>Create only, using the server-generated key. Return only after the write is confirmed.</summary>
    Task<StorageReceipt> StoreAsync(
        ValidatedUpload file,
        Stream source,
        CancellationToken cancellationToken);

    /// <summary>Stores the file and optionally reports cumulative bytes transferred for this file.</summary>
    /// <remarks>The receipt, not the byte count, confirms the write. Implementations without progress can use the default.</remarks>
    Task<StorageReceipt> StoreAsync(
        ValidatedUpload file,
        Stream source,
        IProgress<long> progress,
        CancellationToken cancellationToken) =>
        StoreAsync(file, source, cancellationToken);

    /// <summary>Best-effort rollback of a confirmed write. Use the receipt's version when supported.</summary>
    Task DeleteAsync(
        StorageReceipt receipt,
        CancellationToken cancellationToken);
}

public interface IUploadProgress
{
    ValueTask ReportAsync(
        UploadProgress progress,
        CancellationToken cancellationToken);
}

public interface IUploadFileProgress : IUploadProgress
{
    ValueTask ReportFileAsync(
        UploadFileProgress progress,
        CancellationToken cancellationToken);
}

/// <summary>Optional extension of <see cref="IUploadProgress"/> for receiving per-storage-target progress updates.</summary>
public interface IUploadStorageProgress : IUploadProgress
{
    ValueTask ReportStorageTargetAsync(
        UploadStorageTargetProgress progress,
        CancellationToken cancellationToken);
}

/// <summary>
/// Optional extension of <see cref="IProgress{T}"/> for receiving per-target progress updates alongside
/// the aggregated average byte count reported via <see cref="IProgress{Int64}"/>.
/// </summary>
public interface IStorageTargetProgress : IProgress<long>
{
    void ReportTarget(StorageTargetProgressUpdate update);
}
