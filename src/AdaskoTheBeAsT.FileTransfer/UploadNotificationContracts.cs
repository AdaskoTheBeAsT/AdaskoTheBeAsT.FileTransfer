using System.Text.Json.Serialization;

namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Canonical wire event names shared across all real-time upload notification transports.</summary>
public static class UploadNotificationEventNames
{
    public const string UploadProgress = "UploadProgress";
    public const string UploadFileProgress = "UploadFileProgress";
    public const string UploadMimeDetectorProgress = "UploadMimeDetectorProgress";
    public const string UploadScannerProgress = "UploadScannerProgress";
    public const string UploadStorageTargetProgress = "UploadStorageTargetProgress";
    public const string Heartbeat = "Heartbeat";
}

/// <summary>Unified wire payload for batch-level upload progress updates across SignalR, SSE, and custom transports.</summary>
public sealed record UploadProgressEvent(
    [property: JsonPropertyName("operationId")]
    Guid OperationId,
    [property: JsonPropertyName("stage")] string Stage,
    [property: JsonPropertyName("fileNumber")]
    int? FileNumber,
    [property: JsonPropertyName("bytes")] long? Bytes,
    [property: JsonPropertyName("totalBytes")]
    long? TotalBytes,
    [property: JsonPropertyName("percentage")]
    int? Percentage)
{
    public static UploadProgressEvent From(
        Guid operationId,
        UploadProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return new UploadProgressEvent(
            operationId,
            progress.Stage.ToString(),
            progress.FileNumber,
            progress.Bytes,
            progress.TotalBytes,
            progress.Percentage);
    }
}

/// <summary>Unified wire payload for per-file stage progress updates across SignalR, SSE, and custom transports.</summary>
public sealed record UploadFileProgressEvent(
    [property: JsonPropertyName("operationId")]
    Guid OperationId,
    [property: JsonPropertyName("fileNumber")]
    int FileNumber,
    [property: JsonPropertyName("stage")] string Stage,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("bytes")] long? Bytes,
    [property: JsonPropertyName("totalBytes")]
    long? TotalBytes,
    [property: JsonPropertyName("percentage")]
    int? Percentage)
{
    public static UploadFileProgressEvent From(
        Guid operationId,
        UploadFileProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return new UploadFileProgressEvent(
            operationId,
            progress.FileNumber,
            progress.Stage.ToString(),
            progress.Status.ToString(),
            progress.Bytes,
            progress.TotalBytes,
            progress.Percentage);
    }
}

/// <summary>Unified wire payload for per-storage-target progress updates across SignalR, SSE, and custom transports.</summary>
public sealed record UploadStorageTargetProgressEvent(
    [property: JsonPropertyName("operationId")]
    Guid OperationId,
    [property: JsonPropertyName("fileNumber")]
    int FileNumber,
    [property: JsonPropertyName("targetName")]
    string TargetName,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("bytes")] long? Bytes,
    [property: JsonPropertyName("totalBytes")]
    long? TotalBytes,
    [property: JsonPropertyName("percentage")]
    int? Percentage,
    [property: JsonPropertyName("aggregatedAverageBytes")]
    long? AggregatedAverageBytes,
    [property: JsonPropertyName("aggregatedAveragePercentage")]
    int? AggregatedAveragePercentage,
    [property: JsonPropertyName("error")] string? Error)
{
    public static UploadStorageTargetProgressEvent From(
        Guid operationId,
        UploadStorageTargetProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return new UploadStorageTargetProgressEvent(
            operationId,
            progress.FileNumber,
            progress.TargetName,
            progress.Status.ToString(),
            progress.Bytes,
            progress.TotalBytes,
            progress.Percentage,
            progress.AggregatedAverageBytes,
            progress.AggregatedAveragePercentage,
            progress.Error);
    }
}

/// <summary>Application-facing facade creating per-user, per-operation <see cref="IUploadProgress"/> sinks across all registered transports.</summary>
public interface IUploadProgressNotifier
{
    IUploadProgress ForUser(
        string userId,
        Guid operationId);
}

/// <summary>Pluggable real-time notification transport (for example SignalR, Server-Sent Events, or custom transports).</summary>
public interface IUploadProgressTransport
{
    IUploadProgress ForUser(
        string userId,
        Guid operationId);
}

/// <summary>Transport-neutral message published through a push-stream broker (such as SSE or a distributed pub/sub backplane).</summary>
public sealed record UploadProgressStreamMessage(
    string EventType,
    Guid OperationId,
    object Payload);

/// <summary>Write slice used by push-stream notification transports (and non-web workers) to fan out events to a user's active streams.</summary>
public interface IUploadProgressStreamPublisher
{
    ValueTask PublishAsync(
        string userId,
        UploadProgressStreamMessage message,
        CancellationToken cancellationToken = default);
}

/// <summary>Read slice used by streaming HTTP endpoints (such as SSE) to observe events for a single authenticated user.</summary>
public interface IUploadProgressStreamSubscriber
{
    IAsyncEnumerable<UploadProgressStreamMessage> SubscribeAsync(
        string userId,
        Guid? operationId,
        CancellationToken cancellationToken);
}

/// <summary>No-op <see cref="IUploadProgress"/> implementation honoring all optional progress capability interfaces.</summary>
public sealed class NullUploadProgress
    : IUploadFileProgress, IUploadMimeDetectorProgress, IUploadScannerProgress, IUploadStorageProgress
{
    private NullUploadProgress()
    {
    }

    public static NullUploadProgress Instance { get; } = new();

    public ValueTask ReportAsync(
        UploadProgress progress,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;

    public ValueTask ReportFileAsync(
        UploadFileProgress progress,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;

    public ValueTask ReportMimeDetectorAsync(
        UploadMimeDetectorProgress progress,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;

    public ValueTask ReportScannerAsync(
        UploadScannerProgress progress,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;

    public ValueTask ReportStorageTargetAsync(
        UploadStorageTargetProgress progress,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;
}
