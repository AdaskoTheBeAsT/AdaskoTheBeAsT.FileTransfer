using System.Text.Json.Serialization;

namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Unified wire payload for per-malware-scanner progress updates across SignalR, SSE, and custom transports.</summary>
public sealed record UploadScannerProgressEvent(
    [property: JsonPropertyName("operationId")]
    Guid OperationId,
    [property: JsonPropertyName("fileNumber")]
    int FileNumber,
    [property: JsonPropertyName("scannerName")]
    string ScannerName,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("verdict")]
    string? Verdict,
    [property: JsonPropertyName("detail")]
    string? Detail,
    [property: JsonPropertyName("error")] string? Error,
    [property: JsonPropertyName("durationMilliseconds")]
    double? DurationMilliseconds,
    [property: JsonPropertyName("rulesOrDatabaseVersion")]
    string? RulesOrDatabaseVersion)
{
    public static UploadScannerProgressEvent From(
        Guid operationId,
        UploadScannerProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return new UploadScannerProgressEvent(
            operationId,
            progress.FileNumber,
            progress.ScannerName,
            progress.Status.ToString(),
            progress.Verdict?.ToString(),
            progress.Detail,
            progress.Error,
            progress.DurationMilliseconds,
            progress.RulesOrDatabaseVersion);
    }
}
