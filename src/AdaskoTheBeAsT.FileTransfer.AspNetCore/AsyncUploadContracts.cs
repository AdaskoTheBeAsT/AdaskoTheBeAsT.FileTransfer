using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.AspNetCore.Http;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

/// <summary>Configuration for background Mode 2A worker processing and quarantine expiration reaping.</summary>
public sealed class AsyncUploadProcessingOptions
{
    /// <summary>Bounded in-memory channel capacity for pending Mode 2A upload jobs. Defaults to 1024.</summary>
    public int QueueCapacity { get; set; } = 1024;

    /// <summary>Maximum number of Mode 2A upload jobs processed concurrently by <see cref="UploadProcessingWorker"/>. Defaults to 2.</summary>
    public int MaxConcurrentWorkers { get; set; } = 2;

    /// <summary>How often <see cref="QuarantineReaperHostedService"/> sweeps expired quarantine jobs. Defaults to 5 minutes.</summary>
    public TimeSpan QuarantineReaperInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Maximum expired jobs processed per reaper sweep. Defaults to 100.</summary>
    public int QuarantineReaperBatchSize { get; set; } = 100;

    /// <summary>When <see langword="true"/> (default), <see cref="UploadProcessingWorker"/> re-enqueues unfinished <see cref="UploadJobStatus.PendingScan"/> jobs on startup.</summary>
    public bool RecoverPendingJobsOnStartup { get; set; } = true;
}

/// <summary>Configures an asynchronous validated upload endpoint (Mode 2A, Mode 2B, or Hybrid Mode 1/2).</summary>
public sealed class AsyncUploadEndpointOptions
{
    public string SourceName { get; set; } = string.Empty;

    public string QuarantineTargetName { get; set; } = string.Empty;

    public string DestinationTargetName { get; set; } = string.Empty;

    public string AuthorizationPolicy { get; set; } = string.Empty;

    public string PipelineName { get; set; } = FileTransferDefaults.DefaultPipelineName;

    public UploadLimits? Limits { get; set; }

    public UploadJobMode Mode { get; set; } = UploadJobMode.DeferredWorker;

    public UploadPromotionMode PromotionMode { get; set; } = UploadPromotionMode.CopyAndDelete;

    /// <summary>Number of independent engine verdicts required before promotion (Topology A = 1; Topology B/C > 1).</summary>
    public int ExpectedEngineCount { get; set; } = 1;

    /// <summary>Time after which an unfinished quarantine job becomes eligible for reaping. Defaults to 24 hours.</summary>
    public TimeSpan QuarantineTimeToLive { get; set; } = TimeSpan.FromHours(24);

    /// <summary>Optional URI template for the <c>Location</c> header and response status link, containing <c>{jobId}</c>.</summary>
    public string StatusUrlTemplate { get; set; } = "/uploads/status/{jobId}";

    /// <summary>
    /// Threshold in bytes used by <c>MapHybridValidatedUpload</c>. Requests with a known <c>Content-Length</c>
    /// less than or equal to this value run synchronously (Mode 1, <c>200 OK</c>); larger or chunked requests run
    /// asynchronously (<c>202 Accepted</c>). Defaults to 10 MiB.
    /// </summary>
    public long HybridSyncThresholdBytes { get; set; } = 10L * 1024 * 1024;

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(SourceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(QuarantineTargetName);
        ArgumentException.ThrowIfNullOrWhiteSpace(DestinationTargetName);
        ArgumentException.ThrowIfNullOrWhiteSpace(PipelineName);
        ArgumentException.ThrowIfNullOrWhiteSpace(AuthorizationPolicy);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ExpectedEngineCount);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(QuarantineTimeToLive, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegative(HybridSyncThresholdBytes);
        Limits?.Validate();
    }
}

/// <summary>Configures a Mode 3 direct-to-cloud presigned upload negotiation endpoint.</summary>
public sealed class DirectUploadNegotiationOptions
{
    /// <summary>Keyed <see cref="IUploadStorage"/> (wrapping an <c>IPresignedUploadStorage</c>) or keyed <c>IPresignedUploadStorage</c> name.</summary>
    public string QuarantineTargetName { get; set; } = string.Empty;

    public string DestinationTargetName { get; set; } = string.Empty;

    public string PipelineName { get; set; } = FileTransferDefaults.DefaultPipelineName;

    public string AuthorizationPolicy { get; set; } = string.Empty;

    public TimeSpan PresignedUrlExpiry { get; set; } = TimeSpan.FromMinutes(15);

    public TimeSpan QuarantineTimeToLive { get; set; } = TimeSpan.FromHours(24);

    public long MaxFileBytes { get; set; } = UploadLimits.MaximumFileBytes;

    public IReadOnlyCollection<string> AllowedMimeTypes { get; set; } = [];

    public UploadPromotionMode PromotionMode { get; set; } = UploadPromotionMode.CopyAndDelete;

    public int ExpectedEngineCount { get; set; } = 1;

    public string StatusUrlTemplate { get; set; } = "/uploads/status/{jobId}";

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(QuarantineTargetName);
        ArgumentException.ThrowIfNullOrWhiteSpace(DestinationTargetName);
        ArgumentException.ThrowIfNullOrWhiteSpace(PipelineName);
        ArgumentException.ThrowIfNullOrWhiteSpace(AuthorizationPolicy);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(PresignedUrlExpiry, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(QuarantineTimeToLive, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxFileBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxFileBytes, UploadLimits.MaximumFileBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ExpectedEngineCount);
    }
}

public sealed record DirectUploadNegotiateRequest(
    string FileName,
    string ContentType,
    long Length,
    string? ExpectedSha256 = null);

public sealed record DirectUploadNegotiateResponse(
    Guid JobId,
    string ObjectKey,
    Uri UploadUri,
    string HttpMethod,
    DateTimeOffset ExpiresAtUtc,
    IReadOnlyDictionary<string, string> RequiredHeaders,
    string StatusUrl);

public sealed record DirectUploadCompleteRequest(
    string? Version = null,
    long? Length = null);

public sealed record UploadJobFileStatusDto(
    string Key,
    string FileName,
    string MimeType,
    long Length,
    string? Sha256,
    string? QuarantineId,
    string? DestinationId,
    string? DestinationVersion,
    string? Verdict,
    string? ScannerDetail)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<UploadMimeDetectorOutcome>? MimeDetectors { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? EngineVerdicts { get; init; }
}

public sealed record AsyncUploadAcceptedResponse(
    Guid JobId,
    string Status,
    string Mode,
    string StatusUrl,
    IReadOnlyList<UploadJobFileStatusDto> Files,
    IReadOnlyList<UploadField> Fields);

public sealed record UploadJobStatusResponse(
    Guid JobId,
    string Status,
    string Mode,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? ExpiresAtUtc,
    IReadOnlyList<UploadJobFileStatusDto> Files,
    string? ErrorCode,
    string? ErrorMessage);

/// <summary>Producer-only queue slice used to enqueue Mode 2A upload job identifiers.</summary>
public interface IAsyncUploadQueueWriter
{
    bool TryEnqueue(Guid jobId);
}

/// <summary>Consumer-only queue slice used by <see cref="UploadProcessingWorker"/> to dequeue Mode 2A upload job identifiers.</summary>
public interface IAsyncUploadQueueReader
{
    IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken cancellationToken);
}

/// <summary>Bounded in-process work queue feeding <see cref="UploadProcessingWorker"/> in Mode 2A.</summary>
public interface IAsyncUploadQueue : IAsyncUploadQueueWriter, IAsyncUploadQueueReader;

internal sealed class ChannelAsyncUploadQueue : IAsyncUploadQueue
{
    private readonly Channel<Guid> _channel;

    public ChannelAsyncUploadQueue(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _channel = Channel.CreateBounded<Guid>(
            new BoundedChannelOptions(capacity)
            {
                FullMode = BoundedChannelFullMode.DropWrite,
                SingleReader = false,
                SingleWriter = false,
            });
    }

    public bool TryEnqueue(Guid jobId) => _channel.Writer.TryWrite(jobId);

    public IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);
}

/// <summary>
/// Optional Mode 2B/3 dispatcher that publishes scan jobs to an external broker (such as <c>FileScan.Worker</c>)
/// rather than scanning in-process.
/// </summary>
public interface IAsyncScanDispatcher
{
    Task DispatchAsync(
        UploadJob job,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Mode-aware OCP dispatch strategy for routing asynchronous <see cref="UploadJob"/> instances to local workers,
/// external cloud brokers, or custom dispatch targets.
/// </summary>
public interface IUploadJobDispatcher
{
    /// <summary>Higher priority dispatchers take precedence when multiple dispatchers support a given mode.</summary>
    int Priority { get; }

    bool CanDispatch(UploadJobMode mode);

    Task DispatchAsync(
        UploadJob job,
        CancellationToken cancellationToken = default);
}

/// <summary>Selects and invokes the highest-priority registered <see cref="IUploadJobDispatcher"/> for a job's mode.</summary>
public interface IUploadJobDispatcherSelector
{
    Task DispatchAsync(
        UploadJob job,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Optional capability interface implemented by <see cref="IUploadJobDispatcherSelector"/> implementations
/// that can verify whether a dispatcher is registered for a given <see cref="UploadJobMode"/> before
/// staging files, persisting jobs, or publishing acceptance notifications.
/// </summary>
public interface IUploadJobDispatcherAvailability
{
    bool CanDispatch(UploadJobMode mode);
}

/// <summary>Thrown when no registered <see cref="IUploadJobDispatcher"/> can handle a job's <see cref="UploadJobMode"/>.</summary>
public sealed class UploadDispatcherUnavailableException(
    UploadJobMode mode,
    string message) : InvalidOperationException(message)
{
    public UploadJobMode Mode { get; } = mode;
}

/// <summary>In-process Mode 2A (and Mode 3 local fallback) dispatcher backed by <see cref="IAsyncUploadQueueWriter"/>.</summary>
public sealed class LocalQueueUploadJobDispatcher(IAsyncUploadQueueWriter queue) : IUploadJobDispatcher
{
    private readonly IAsyncUploadQueueWriter _queue = queue ?? throw new ArgumentNullException(nameof(queue));

    public int Priority => 100;

    public bool CanDispatch(UploadJobMode mode) =>
        mode is UploadJobMode.DeferredWorker or UploadJobMode.DirectToCloud;

    public Task DispatchAsync(
        UploadJob job,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (!_queue.TryEnqueue(job.JobId))
        {
            throw new UploadRejectedException(
                UploadError.Busy,
                "The asynchronous upload queue is currently full.");
        }

        return Task.CompletedTask;
    }
}

/// <summary>Adapts any registered external <see cref="IAsyncScanDispatcher"/> for Mode 2B (<c>CloudAsync</c>) and Mode 3 (<c>DirectToCloud</c>).</summary>
public sealed class ExternalAsyncScanDispatcherAdapter(
    IAsyncScanDispatcher? externalDispatcher = null) : IUploadJobDispatcher
{
    public int Priority => 200;

    public bool CanDispatch(UploadJobMode mode) =>
        externalDispatcher is not null
        && mode is UploadJobMode.CloudAsync or UploadJobMode.DirectToCloud;

    public Task DispatchAsync(
        UploadJob job,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (externalDispatcher is null)
        {
            throw new UploadDispatcherUnavailableException(
                job.Mode,
                $"Mode '{job.Mode}' requires an IAsyncScanDispatcher registration.");
        }

        return externalDispatcher.DispatchAsync(job, cancellationToken);
    }
}

/// <summary>Default <see cref="IUploadJobDispatcherSelector"/> choosing the highest-priority applicable <see cref="IUploadJobDispatcher"/>.</summary>
public sealed class DefaultUploadJobDispatcherSelector
    : IUploadJobDispatcherSelector, IUploadJobDispatcherAvailability
{
    private readonly IUploadJobDispatcher[] _dispatchers;

    public DefaultUploadJobDispatcherSelector(IEnumerable<IUploadJobDispatcher> dispatchers)
    {
        ArgumentNullException.ThrowIfNull(dispatchers);
        _dispatchers = dispatchers
            .Where(static d => d is not null)
            .OrderByDescending(static d => d.Priority)
            .ToArray();
    }

    public bool CanDispatch(UploadJobMode mode)
    {
        for (var i = 0; i < _dispatchers.Length; i++)
        {
            if (_dispatchers[i].CanDispatch(mode))
            {
                return true;
            }
        }

        return false;
    }

    public Task DispatchAsync(
        UploadJob job,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        for (var i = 0; i < _dispatchers.Length; i++)
        {
            if (_dispatchers[i].CanDispatch(job.Mode))
            {
                return _dispatchers[i].DispatchAsync(job, cancellationToken);
            }
        }

        throw new UploadDispatcherUnavailableException(
            job.Mode,
            FormatUnavailableMessage(job.Mode));
    }

    internal static string FormatUnavailableMessage(UploadJobMode mode) =>
        mode == UploadJobMode.CloudAsync
            ? "Mode 2B (CloudAsync) requires an IAsyncScanDispatcher registration."
            : $"No IUploadJobDispatcher is configured for mode '{mode}'.";
}

/// <summary>Tracks cancellation tokens for in-flight asynchronous upload jobs so <c>MapUploadCancel</c> can interrupt work.</summary>
public interface IUploadJobCancellationRegistry
{
    CancellationTokenSource Register(
        Guid jobId,
        CancellationToken hostStoppingToken);

    void Unregister(
        Guid jobId,
        CancellationTokenSource cts);

    bool TryCancel(Guid jobId);
}

internal sealed class UploadJobCancellationRegistry : IUploadJobCancellationRegistry
{
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _active = new();

    public CancellationTokenSource Register(
        Guid jobId,
        CancellationToken hostStoppingToken)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(hostStoppingToken);
        _active[jobId] = cts;
        return cts;
    }

    public void Unregister(
        Guid jobId,
        CancellationTokenSource cts)
    {
        _active.TryRemove(new KeyValuePair<Guid, CancellationTokenSource>(jobId, cts));
    }

    public bool TryCancel(Guid jobId)
    {
        if (_active.TryGetValue(jobId, out var cts))
        {
            try
            {
                cts.Cancel();
                return true;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }

        return false;
    }
}

/// <summary>
/// Aggregates cross-cutting optional runtime collaborators (quarantine cleanup, domain event notification,
/// user progress reporting, and clock) shared by async upload executors and processors.
/// </summary>
public interface IUploadJobRuntimeServices
{
    IQuarantineCleanupService QuarantineCleanup { get; }

    IUploadJobEventNotifier EventNotifier { get; }

    IUploadProgressNotifier? ProgressNotifier { get; }

    TimeProvider TimeProvider { get; }
}

/// <summary>Default DI-friendly <see cref="IUploadJobRuntimeServices"/> implementation.</summary>
public sealed class DefaultUploadJobRuntimeServices(
    IQuarantineCleanupService? quarantineCleanup = null,
    IUploadJobEventNotifier? eventNotifier = null,
    IUploadProgressNotifier? progressNotifier = null,
    TimeProvider? timeProvider = null) : IUploadJobRuntimeServices
{
    public static DefaultUploadJobRuntimeServices Default { get; } = new();

    public IQuarantineCleanupService QuarantineCleanup { get; } =
        quarantineCleanup ?? DefaultQuarantineCleanupService.Instance;

    public IUploadJobEventNotifier EventNotifier { get; } =
        eventNotifier ?? new DefaultUploadJobEventNotifier();

    public IUploadProgressNotifier? ProgressNotifier { get; } = progressNotifier;

    public TimeProvider TimeProvider { get; } = timeProvider ?? TimeProvider.System;
}

internal static class UploadJobHttpMapper
{
    public static bool TryParseUploadId(
        HttpContext context,
        out Guid id)
    {
        if (context.Request.Headers["X-Upload-Id"] is { Count: 1 } ids
            && Guid.TryParseExact(ids[0], "D", out id)
            && id != Guid.Empty)
        {
            return true;
        }

        id = Guid.Empty;
        return false;
    }

    public static bool TryParseRouteJobId(
        HttpContext context,
        string routeParameterName,
        out Guid jobId)
    {
        var rawId = context.Request.RouteValues[routeParameterName]?.ToString();
        if (Guid.TryParse(rawId, out jobId) && jobId != Guid.Empty)
        {
            return true;
        }

        jobId = Guid.Empty;
        return false;
    }

    public static string FormatStatusUrl(
        string template,
        Guid jobId)
    {
        var formattedId = jobId.ToString("D", CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(template))
        {
            return $"/uploads/status/{formattedId}";
        }

        return template.Replace("{jobId}", formattedId, StringComparison.OrdinalIgnoreCase);
    }

    public static UploadJobStatusResponse ToStatusResponse(UploadJob job) => new(
        JobId: job.JobId,
        Status: job.Status.ToString(),
        Mode: job.Mode.ToString(),
        CreatedAtUtc: job.CreatedAtUtc,
        UpdatedAtUtc: job.UpdatedAtUtc,
        ExpiresAtUtc: job.ExpiresAtUtc,
        Files: MapFiles(job.Files),
        ErrorCode: job.ErrorCode,
        ErrorMessage: job.ErrorMessage);

    public static UploadJobFileStatusDto[] MapFiles(IReadOnlyList<UploadJobFile> files)
    {
        var mapped = new UploadJobFileStatusDto[files.Count];
        for (var i = 0; i < files.Count; i++)
        {
            var f = files[i];
            Dictionary<string, string>? engineVerdicts = null;
            if (f.EngineVerdicts is { Count: > 0 })
            {
                engineVerdicts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in f.EngineVerdicts)
                {
                    engineVerdicts[entry.Key] = entry.Value.ToString();
                }
            }

            mapped[i] = new UploadJobFileStatusDto(
                Key: f.File.Key,
                FileName: f.File.Original.FileName,
                MimeType: f.File.MimeType,
                Length: f.File.Length,
                Sha256: f.File.Sha256,
                QuarantineId: f.QuarantineReceipt.Id,
                DestinationId: f.DestinationReceipt?.Id,
                DestinationVersion: f.DestinationReceipt?.Version,
                Verdict: f.Verdict?.ToString(),
                ScannerDetail: f.ScannerDetail)
            {
                MimeDetectors = f.File.MimeDetectors,
                EngineVerdicts = engineVerdicts,
            };
        }

        return mapped;
    }
}
