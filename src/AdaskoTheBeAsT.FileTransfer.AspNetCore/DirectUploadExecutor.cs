using System.Security.Claims;
using AdaskoTheBeAsT.Storage.Abstractions;
using Microsoft.AspNetCore.Http;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

/// <summary>Executes Mode 3 direct-to-cloud presigned upload negotiation and manual completion dispatch.</summary>
public interface IDirectUploadExecutor
{
    Task<IResult> NegotiateAsync(
        HttpContext context,
        DirectUploadNegotiationOptions options,
        DirectUploadNegotiateRequest request,
        CancellationToken cancellationToken = default);

    Task<IResult> CompleteAsync(
        HttpContext context,
        string routeParameterName,
        DirectUploadCompleteRequest? request,
        CancellationToken cancellationToken = default);
}

/// <summary>Default <see cref="IDirectUploadExecutor"/> using <see cref="IUploadExecutionScopeFactory"/> and <see cref="IUploadJobDispatcherSelector"/>.</summary>
public sealed class DefaultDirectUploadExecutor(
    IUploadExecutionScopeFactory scopeFactory,
    IUploadJobStore jobStore,
    IUploadJobDispatcherSelector dispatcherSelector,
    IUploadJobEventNotifier? eventNotifier = null,
    TimeProvider? timeProvider = null) : IDirectUploadExecutor
{
    private readonly IUploadExecutionScopeFactory _scopeFactory =
        scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));

    private readonly IUploadJobStore _jobStore = jobStore ?? throw new ArgumentNullException(nameof(jobStore));

    private readonly IUploadJobDispatcherSelector _dispatcherSelector =
        dispatcherSelector ?? throw new ArgumentNullException(nameof(dispatcherSelector));

    private readonly IUploadJobEventNotifier _eventNotifier =
        eventNotifier ?? new DefaultUploadJobEventNotifier();

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<IResult> NegotiateAsync(
        HttpContext context,
        DirectUploadNegotiationOptions options,
        DirectUploadNegotiateRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(request);

        if (context.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 } userId)
        {
            return Results.Forbid();
        }

        if (string.IsNullOrWhiteSpace(request.FileName)
            || string.IsNullOrWhiteSpace(request.ContentType)
            || request.Length <= 0)
        {
            return Results.BadRequest(new { error = nameof(UploadError.InvalidUpload) });
        }

        if (request.Length > options.MaxFileBytes)
        {
            return Results.Json(
                new { error = nameof(UploadError.TooLarge) },
                statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        var trimmedMime = request.ContentType.Trim();
        if (options.AllowedMimeTypes.Count > 0
            && !options.AllowedMimeTypes.Any(m => string.Equals(
                m.Trim(),
                trimmedMime,
                StringComparison.OrdinalIgnoreCase)))
        {
            return Results.Json(
                new { error = nameof(UploadError.MimeNotAllowed) },
                statusCode: StatusCodes.Status415UnsupportedMediaType);
        }

        using var scope = _scopeFactory.FromServiceProvider(context.RequestServices);
        var presignedStorage = scope.GetPresignedStorageOrDefault(options.QuarantineTargetName);
        if (presignedStorage is null)
        {
            return Results.Problem(
                title: "Direct upload unavailable.",
                detail:
                $"Quarantine target '{options.QuarantineTargetName}' does not support presigned direct uploads.",
                statusCode: StatusCodes.Status501NotImplemented);
        }

        var jobId = UploadJobHttpMapper.TryParseUploadId(context, out var headerId) ? headerId : Guid.NewGuid();
        var objectKey = Guid.NewGuid().ToString("N");
        var presignedRequest = new PresignedUploadRequest(
            ObjectKey: objectKey,
            ExpiresIn: options.PresignedUrlExpiry,
            ContentType: trimmedMime,
            MaxBytes: request.Length);

        var target = await presignedStorage.CreatePresignedUploadAsync(presignedRequest, cancellationToken)
            .ConfigureAwait(false);

        var now = _timeProvider.GetUtcNow();
        var validated = new ValidatedUpload(
            Key: objectKey,
            Original: new IncomingUpload("direct", request.FileName.Trim()),
            MimeType: trimmedMime,
            Length: request.Length,
            Extension: Path.GetExtension(request.FileName.Trim()),
            Sha256: string.IsNullOrWhiteSpace(request.ExpectedSha256)
                ? null
                : request.ExpectedSha256.Trim().ToLowerInvariant());

        var job = new UploadJob
        {
            JobId = jobId,
            OwnerId = userId,
            Mode = UploadJobMode.DirectToCloud,
            Status = UploadJobStatus.PendingScan,
            PipelineName = options.PipelineName,
            QuarantineTargetName = options.QuarantineTargetName,
            DestinationTargetName = options.DestinationTargetName,
            Files = [new UploadJobFile(validated, new StorageReceipt(objectKey))],
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            ExpiresAtUtc = now.Add(options.QuarantineTimeToLive),
            ExpectedEngineCount = options.ExpectedEngineCount,
            PromotionMode = options.PromotionMode,
        };

        await _jobStore.CreateAsync(job, cancellationToken).ConfigureAwait(false);
        await _eventNotifier.NotifyBestEffortAsync(job, UploadEventType.UploadAccepted, CancellationToken.None)
            .ConfigureAwait(false);

        var statusUrl = UploadJobHttpMapper.FormatStatusUrl(options.StatusUrlTemplate, job.JobId);
        var response = new DirectUploadNegotiateResponse(
            JobId: job.JobId,
            ObjectKey: objectKey,
            UploadUri: target.UploadUri,
            HttpMethod: target.HttpMethod,
            ExpiresAtUtc: target.ExpiresAtUtc,
            RequiredHeaders: target.RequiredHeaders,
            StatusUrl: statusUrl);
        return Results.Created(statusUrl, response);
    }

    public async Task<IResult> CompleteAsync(
        HttpContext context,
        string routeParameterName,
        DirectUploadCompleteRequest? request,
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

        if (job.Status != UploadJobStatus.PendingScan)
        {
            return Results.Conflict(
                new
                {
                    error = "InvalidJobState",
                    status = job.Status.ToString(),
                });
        }

        var updatedJob = await ApplyCompletionMetadataAsync(jobId, job, request, cancellationToken)
            .ConfigureAwait(false);

        try
        {
            await _dispatcherSelector.DispatchAsync(updatedJob, cancellationToken).ConfigureAwait(false);
        }
        catch (UploadRejectedException error)
        {
            return UploadEndpoints.ToResult(error);
        }
        catch (UploadDispatcherUnavailableException)
        {
            return Results.Problem(
                title: "No async scan dispatcher configured.",
                detail: "Register AddAsyncUploadProcessing() or an IAsyncScanDispatcher.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        return Results.Accepted(value: UploadJobHttpMapper.ToStatusResponse(updatedJob));
    }

    private async Task<UploadJob> ApplyCompletionMetadataAsync(
        Guid jobId,
        UploadJob job,
        DirectUploadCompleteRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null || job.Files.Count != 1)
        {
            return job;
        }

        var now = _timeProvider.GetUtcNow();
        var currentFile = job.Files[0];
        var updatedFile = currentFile with
        {
            File = request.Length is > 0
                ? currentFile.File with { Length = request.Length.Value }
                : currentFile.File,
            QuarantineReceipt = !string.IsNullOrWhiteSpace(request.Version)
                ? currentFile.QuarantineReceipt with { Version = request.Version.Trim() }
                : currentFile.QuarantineReceipt,
        };

        return await _jobStore.TryUpdateAsync(
            jobId,
            existing => existing.Status != UploadJobStatus.PendingScan
                ? null
                : existing with
                {
                    Files = [updatedFile],
                    UpdatedAtUtc = now,
                },
            cancellationToken).ConfigureAwait(false) ?? job;
    }
}
