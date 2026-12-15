using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

/// <summary>Executes HTTP asynchronous upload submission (Mode 2A/2B), status polling, and job cancellation.</summary>
public interface IAsyncUploadExecutor
{
    Task<IResult> ExecuteAsync(
        HttpContext context,
        AsyncUploadEndpointOptions options,
        CancellationToken cancellationToken = default);

    Task<IResult> GetStatusAsync(
        HttpContext context,
        string routeParameterName,
        CancellationToken cancellationToken = default);

    Task<IResult> CancelAsync(
        HttpContext context,
        string routeParameterName,
        CancellationToken cancellationToken = default);
}

/// <summary>Default <see cref="IAsyncUploadExecutor"/> coordinating staging, job persistence, polymorphic dispatch, progress, and events.</summary>
public sealed class DefaultAsyncUploadExecutor(
    IUploadExecutionScopeFactory scopeFactory,
    IUploadJobStore jobStore,
    IUploadJobDispatcherSelector dispatcherSelector,
    IUploadJobCancellationRegistry cancellationRegistry,
    IUploadJobRuntimeServices? runtimeServices = null) : IAsyncUploadExecutor
{
    private readonly IUploadExecutionScopeFactory _scopeFactory =
        scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));

    private readonly IUploadJobStore _jobStore = jobStore ?? throw new ArgumentNullException(nameof(jobStore));

    private readonly IUploadJobDispatcherSelector _dispatcherSelector =
        dispatcherSelector ?? throw new ArgumentNullException(nameof(dispatcherSelector));

    private readonly IUploadJobCancellationRegistry _cancellationRegistry =
        cancellationRegistry ?? throw new ArgumentNullException(nameof(cancellationRegistry));

    private readonly IQuarantineCleanupService _quarantineCleanup =
        (runtimeServices ?? DefaultUploadJobRuntimeServices.Default).QuarantineCleanup;

    private readonly IUploadJobEventNotifier _eventNotifier =
        (runtimeServices ?? DefaultUploadJobRuntimeServices.Default).EventNotifier;

    private readonly IUploadProgressNotifier? _progressNotifier =
        (runtimeServices ?? DefaultUploadJobRuntimeServices.Default).ProgressNotifier;

    private readonly TimeProvider _timeProvider =
        (runtimeServices ?? DefaultUploadJobRuntimeServices.Default).TimeProvider;

    public async Task<IResult> ExecuteAsync(
        HttpContext context,
        AsyncUploadEndpointOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);

        if (context.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 } userId)
        {
            return Results.Forbid();
        }

        if (!UploadJobHttpMapper.TryParseUploadId(context, out var jobId))
        {
            return Results.BadRequest(new { error = "InvalidUploadId" });
        }

        if (_dispatcherSelector is IUploadJobDispatcherAvailability availability
            && !availability.CanDispatch(options.Mode))
        {
            return Results.Problem(
                title: "Async scan dispatcher unavailable.",
                detail: DefaultUploadJobDispatcherSelector.FormatUnavailableMessage(options.Mode),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        using var scope = _scopeFactory.FromServiceProvider(context.RequestServices);
        var source = scope.GetRequiredSource(options.SourceName);
        var pipeline = scope.GetRequiredPipeline(options.PipelineName);
        var quarantine = scope.GetRequiredUploadStorage(options.QuarantineTargetName);

        var configured = options.Limits ?? source.DefaultLimits;
        var effective = pipeline.EffectiveLimits(configured);
        source.ConfigureRequest(context, effective);

        var rawProgress = _progressNotifier?.ForUser(userId, jobId);
        var pipelineProgress = rawProgress is null ? null : source.CreateProgress(context, rawProgress);
        var sourceProgress = pipelineProgress ?? NullUploadProgress.Instance;

        UploadBatchResult quarantined;
        try
        {
            quarantined = await pipeline.StageToQuarantineAsync(
                (
                    workspace,
                    ct) => source.ReceiveAsync(context, workspace, sourceProgress, ct),
                quarantine,
                configured,
                pipelineProgress,
                cancellationToken).ConfigureAwait(false);
        }
        catch (UploadRejectedException error)
        {
            return UploadEndpoints.ToResult(error);
        }
        catch (BadHttpRequestException error)
        {
            return Results.StatusCode(error.StatusCode);
        }

        var now = _timeProvider.GetUtcNow();
        var jobFiles = new UploadJobFile[quarantined.Files.Count];
        for (var i = 0; i < quarantined.Files.Count; i++)
        {
            jobFiles[i] = new UploadJobFile(quarantined.Files[i].File, quarantined.Files[i].Storage);
        }

        var job = new UploadJob
        {
            JobId = jobId,
            OwnerId = userId,
            Mode = options.Mode,
            Status = UploadJobStatus.PendingScan,
            PipelineName = options.PipelineName,
            QuarantineTargetName = options.QuarantineTargetName,
            DestinationTargetName = options.DestinationTargetName,
            Files = jobFiles,
            Fields = quarantined.Fields,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            ExpiresAtUtc = now.Add(options.QuarantineTimeToLive),
            ExpectedEngineCount = options.ExpectedEngineCount,
            PromotionMode = options.PromotionMode,
        };

        await _jobStore.CreateAsync(job, cancellationToken).ConfigureAwait(false);

        // Emit acceptance notifications before dispatching so concurrent workers or external
        // brokers cannot publish Scanning/ScanCompleted/UploadPromoted ahead of UploadAccepted.
        if (rawProgress is not null)
        {
            await UploadPipeline.ReportAsync(
                rawProgress,
                new UploadProgress(UploadStage.PendingScan),
                CancellationToken.None).ConfigureAwait(false);
        }

        await _eventNotifier.NotifyBestEffortAsync(job, UploadEventType.UploadAccepted, CancellationToken.None)
            .ConfigureAwait(false);

        try
        {
            await _dispatcherSelector.DispatchAsync(job, cancellationToken).ConfigureAwait(false);
        }
        catch (UploadDispatcherUnavailableException error)
        {
            await RollbackAcceptedJobAsync(
                    quarantine,
                    job,
                    rawProgress,
                    canceled: false,
                    errorCode: "DispatcherUnavailable",
                    errorMessage: error.Message)
                .ConfigureAwait(false);
            return Results.Problem(
                title: "Async scan dispatcher unavailable.",
                detail: error.Message,
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (UploadRejectedException error)
        {
            await RollbackAcceptedJobAsync(
                    quarantine,
                    job,
                    rawProgress,
                    canceled: false,
                    errorCode: error.Error.ToString(),
                    errorMessage: error.Message)
                .ConfigureAwait(false);
            return UploadEndpoints.ToResult(error);
        }
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested)
        {
            await RollbackAcceptedJobAsync(
                    quarantine,
                    job,
                    rawProgress,
                    canceled: true,
                    errorCode: "Canceled",
                    errorMessage: error.Message)
                .ConfigureAwait(false);
            throw;
        }
        catch (Exception error)
        {
            await RollbackAcceptedJobAsync(
                    quarantine,
                    job,
                    rawProgress,
                    canceled: false,
                    errorCode: "DispatchFailed",
                    errorMessage: error.Message)
                .ConfigureAwait(false);
            throw;
        }

        var statusUrl = UploadJobHttpMapper.FormatStatusUrl(options.StatusUrlTemplate, job.JobId);
        var response = new AsyncUploadAcceptedResponse(
            JobId: job.JobId,
            Status: job.Status.ToString(),
            Mode: job.Mode.ToString(),
            StatusUrl: statusUrl,
            Files: UploadJobHttpMapper.MapFiles(job.Files),
            Fields: job.Fields);
        return Results.Accepted(statusUrl, response);
    }

    public async Task<IResult> GetStatusAsync(
        HttpContext context,
        string routeParameterName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(routeParameterName);

        if (context.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 } userId)
        {
            return Results.Forbid();
        }

        if (!UploadJobHttpMapper.TryParseRouteJobId(context, routeParameterName, out var jobId))
        {
            return Results.BadRequest(new { error = "InvalidJobId" });
        }

        var job = await _jobStore.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job is null || !string.Equals(job.OwnerId, userId, StringComparison.Ordinal))
        {
            return Results.NotFound(new { error = "NotFound" });
        }

        return Results.Ok(UploadJobHttpMapper.ToStatusResponse(job));
    }

    public async Task<IResult> CancelAsync(
        HttpContext context,
        string routeParameterName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(routeParameterName);

        if (context.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 } userId)
        {
            return Results.Forbid();
        }

        if (!UploadJobHttpMapper.TryParseRouteJobId(context, routeParameterName, out var jobId))
        {
            return Results.BadRequest(new { error = "InvalidJobId" });
        }

        var existing = await _jobStore.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (existing is null || !string.Equals(existing.OwnerId, userId, StringComparison.Ordinal))
        {
            return Results.NotFound(new { error = "NotFound" });
        }

        if (existing.IsTerminal)
        {
            return Results.Conflict(
                new
                {
                    error = "JobAlreadyTerminal",
                    status = existing.Status.ToString(),
                });
        }

        var now = _timeProvider.GetUtcNow();
        var canceled = await _jobStore.TryUpdateAsync(
            jobId,
            current => current.IsTerminal
                ? null
                : current with
                {
                    Status = UploadJobStatus.Canceled,
                    UpdatedAtUtc = now,
                    ErrorCode = "Canceled",
                    ErrorMessage = "Canceled by caller.",
                },
            cancellationToken).ConfigureAwait(false);

        if (canceled is null)
        {
            return Results.Conflict(new { error = "JobAlreadyTerminal" });
        }

        _cancellationRegistry.TryCancel(jobId);

        using var scope = _scopeFactory.FromServiceProvider(context.RequestServices);
        if (scope.GetUploadStorageOrDefault(canceled.QuarantineTargetName) is { } quarantineStorage)
        {
            await _quarantineCleanup.DeleteBestEffortAsync(
                quarantineStorage,
                canceled.Files,
                cancellationToken: CancellationToken.None).ConfigureAwait(false);
        }

        if (_progressNotifier is not null)
        {
            await UploadPipeline.ReportAsync(
                _progressNotifier.ForUser(userId, jobId),
                new UploadProgress(UploadStage.Canceled),
                CancellationToken.None).ConfigureAwait(false);
        }

        await _eventNotifier.NotifyBestEffortAsync(canceled, UploadEventType.UploadCanceled, CancellationToken.None)
            .ConfigureAwait(false);

        return Results.Ok(UploadJobHttpMapper.ToStatusResponse(canceled));
    }

    private async Task RollbackAcceptedJobAsync(
        IUploadStorage quarantine,
        UploadJob job,
        IUploadProgress? rawProgress,
        bool canceled,
        string errorCode,
        string errorMessage)
    {
        await _jobStore.DeleteAsync(job.JobId, CancellationToken.None).ConfigureAwait(false);
        await _quarantineCleanup.DeleteBestEffortAsync(
            quarantine,
            job.Files,
            cancellationToken: CancellationToken.None).ConfigureAwait(false);

        if (rawProgress is not null)
        {
            await UploadPipeline.ReportAsync(
                rawProgress,
                new UploadProgress(canceled ? UploadStage.Canceled : UploadStage.Failed),
                CancellationToken.None).ConfigureAwait(false);
        }

        var terminalJob = job with
        {
            Status = canceled ? UploadJobStatus.Canceled : UploadJobStatus.Failed,
            UpdatedAtUtc = _timeProvider.GetUtcNow(),
            ErrorCode = errorCode,
            ErrorMessage = errorMessage,
        };
        await _eventNotifier.NotifyBestEffortAsync(
                terminalJob,
                canceled ? UploadEventType.UploadCanceled : UploadEventType.UploadFailed,
                CancellationToken.None)
            .ConfigureAwait(false);
    }
}
