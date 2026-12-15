using System.Globalization;
using System.Security.Claims;
using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Source.Tus;

/// <summary>
/// Executes Tus 1.0.0 resumable upload protocol verbs (<c>OPTIONS</c>, <c>POST</c>, <c>HEAD</c>, <c>PATCH</c>, <c>DELETE</c>)
/// against a named <see cref="ITusUploadStore"/>, <see cref="UploadPipeline"/>, and <see cref="IUploadStorage"/>.
/// </summary>
public interface ITusUploadExecutor
{
    IResult HandleOptions(
        HttpContext context,
        string pipelineName,
        UploadLimits configuredLimits);

    Task<IResult> HandleCreateAsync(
        HttpContext context,
        TusUploadEndpointOptions options,
        UploadLimits configuredLimits);

    Task<IResult> HandleHeadAsync(
        HttpContext context,
        TusUploadEndpointOptions options,
        string uploadId);

    Task<IResult> HandlePatchAsync(
        HttpContext context,
        TusUploadEndpointOptions options,
        UploadLimits configuredLimits,
        string uploadId);

    Task<IResult> HandleDeleteAsync(
        HttpContext context,
        TusUploadEndpointOptions options,
        string uploadId);
}

internal sealed class DefaultTusUploadExecutor : ITusUploadExecutor
{
    public IResult HandleOptions(
        HttpContext context,
        string pipelineName,
        UploadLimits configuredLimits)
    {
        var pipeline = context.RequestServices.GetRequiredKeyedService<UploadPipeline>(pipelineName);
        var effective = pipeline.EffectiveLimits(configuredLimits);

        context.Response.Headers[TusProtocol.ResumableHeader] = TusProtocol.Version;
        context.Response.Headers[TusProtocol.VersionHeader] = TusProtocol.Version;
        context.Response.Headers[TusProtocol.ExtensionHeader] = TusProtocol.SupportedExtensions;
        context.Response.Headers[TusProtocol.MaxSizeHeader] =
            effective.MaxFileBytes.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers[TusProtocol.ChecksumAlgorithmHeader] = TusProtocol.SupportedChecksumAlgorithms;
        return Results.NoContent();
    }

    public async Task<IResult> HandleCreateAsync(
        HttpContext context,
        TusUploadEndpointOptions options,
        UploadLimits configuredLimits)
    {
        if (!TryValidateRequest(context, out var userId, out var validationError))
        {
            return validationError!;
        }

        var requestContext = CreateRequestContext(context, options, configuredLimits);
        var effective = requestContext.Pipeline.EffectiveLimits(configuredLimits);
        if (!TryParseCreateHeaders(context, effective, out var parsed, out var headerError))
        {
            return headerError!;
        }

        var operationId = TryParseUploadId(context);
        var (session, createError) = await TryCreateSessionAsync(
            requestContext.Store,
            new TusCreateSessionRequest(
                userId,
                parsed!.FileName,
                parsed.FieldName,
                parsed.UploadLength,
                options.SessionExpiration,
                parsed.Fields,
                operationId),
            context.RequestAborted).ConfigureAwait(false);
        if (createError is not null)
        {
            return createError;
        }

        if (IsPatchContentType(context.Request.ContentType))
        {
            return await HandleInlineUploadAsync(requestContext, userId, session!, operationId, effective)
                .ConfigureAwait(false);
        }

        SetSessionHeaders(context, session!, includeLocation: true);
        return Results.StatusCode(StatusCodes.Status201Created);
    }

    public async Task<IResult> HandleHeadAsync(
        HttpContext context,
        TusUploadEndpointOptions options,
        string uploadId)
    {
        if (!TryValidateRequest(context, out var userId, out var validationError))
        {
            return validationError!;
        }

        var store = context.RequestServices.GetRequiredKeyedService<ITusUploadStore>(options.StoreName);
        var session = await store.GetAsync(uploadId, context.RequestAborted).ConfigureAwait(false);
        if (session is null)
        {
            return Results.NotFound();
        }

        if (!string.Equals(session.OwnerId, userId, StringComparison.Ordinal))
        {
            return Results.Forbid();
        }

        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers[TusProtocol.ResumableHeader] = TusProtocol.Version;
        context.Response.Headers[TusProtocol.UploadOffsetHeader] =
            session.UploadOffset.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers[TusProtocol.UploadLengthHeader] =
            session.UploadLength.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers[TusProtocol.UploadExpiresHeader] =
            session.ExpiresAtUtc.ToString("R", CultureInfo.InvariantCulture);
        return Results.Ok();
    }

    public async Task<IResult> HandlePatchAsync(
        HttpContext context,
        TusUploadEndpointOptions options,
        UploadLimits configuredLimits,
        string uploadId)
    {
        if (!TryValidateRequest(context, out var userId, out var validationError))
        {
            return validationError!;
        }

        if (!TryParsePatchHeaders(context, out var expectedOffset, out var checksum, out var headerError))
        {
            return headerError!;
        }

        var requestContext = CreateRequestContext(context, options, configuredLimits);
        var effective = requestContext.Pipeline.EffectiveLimits(configuredLimits);
        ConfigureBodySize(context, effective.MaxFileBytes);

        var existing = await requestContext.Store.GetAsync(uploadId, context.RequestAborted).ConfigureAwait(false);
        if (existing is null)
        {
            return Results.NotFound();
        }

        if (!string.Equals(existing.OwnerId, userId, StringComparison.Ordinal))
        {
            return Results.Forbid();
        }

        var operationId = TryParseUploadId(context) ?? existing.OperationId;
        var progress = TryCreateProgress(context.RequestServices, userId, operationId);
        var receiveProgress = progress is null
            ? null
            : new TusReceivingProgress(progress, existing.UploadLength, context.RequestAborted);

        var (append, appendError) = await TryAppendAsync(
            requestContext.Store,
            new TusAppendRequest(
                uploadId,
                userId,
                expectedOffset,
                context.Request.Body,
                context.Request.ContentLength,
                checksum,
                receiveProgress),
            context.RequestAborted).ConfigureAwait(false);
        if (appendError is not null)
        {
            return appendError;
        }

        if (MapAppendFailure(context, append!) is { } statusFailure)
        {
            return statusFailure;
        }

        return await CompletePatchAsync(requestContext, append!.Session!, progress).ConfigureAwait(false);
    }

    public async Task<IResult> HandleDeleteAsync(
        HttpContext context,
        TusUploadEndpointOptions options,
        string uploadId)
    {
        if (!TryValidateRequest(context, out var userId, out var validationError))
        {
            return validationError!;
        }

        var store = context.RequestServices.GetRequiredKeyedService<ITusUploadStore>(options.StoreName);
        var session = await store.GetAsync(uploadId, context.RequestAborted).ConfigureAwait(false);
        if (session is null)
        {
            return Results.NotFound();
        }

        if (!string.Equals(session.OwnerId, userId, StringComparison.Ordinal))
        {
            return Results.Forbid();
        }

        await store.DeleteAsync(uploadId, context.RequestAborted).ConfigureAwait(false);
        context.Response.Headers[TusProtocol.ResumableHeader] = TusProtocol.Version;
        return Results.NoContent();
    }

    private static TusRequestContext CreateRequestContext(
        HttpContext context,
        TusUploadEndpointOptions options,
        UploadLimits configuredLimits)
    {
        var services = context.RequestServices;
        return new TusRequestContext(
            context,
            services.GetRequiredKeyedService<ITusUploadStore>(options.StoreName),
            services.GetRequiredKeyedService<UploadPipeline>(options.PipelineName),
            services.GetRequiredKeyedService<IUploadStorage>(options.TargetName),
            configuredLimits,
            options);
    }

    private static bool TryValidateRequest(
        HttpContext context,
        out string userId,
        out IResult? errorResult)
    {
        userId = string.Empty;
        if (!TryValidateResumableHeader(context, out errorResult))
        {
            return false;
        }

        if (context.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 } resolvedUserId)
        {
            errorResult = Results.Forbid();
            return false;
        }

        userId = resolvedUserId;
        errorResult = null;
        return true;
    }

    private static bool TryParseCreateHeaders(
        HttpContext context,
        UploadLimits effective,
        out ParsedCreateHeaders? parsed,
        out IResult? errorResult)
    {
        parsed = null;
        if (context.Request.Headers[TusProtocol.UploadLengthHeader] is not { Count: 1 } lengthValues
            || !long.TryParse(lengthValues[0], NumberStyles.None, CultureInfo.InvariantCulture, out var uploadLength)
            || uploadLength <= 0)
        {
            errorResult = Results.BadRequest(new { error = "InvalidUpload" });
            return false;
        }

        if (uploadLength > effective.MaxFileBytes)
        {
            errorResult = UploadEndpoints.ToResult(
                new UploadRejectedException(UploadError.TooLarge, "Upload-Length exceeds the allowed maximum."));
            return false;
        }

        var rawMetadata = context.Request.Headers[TusProtocol.UploadMetadataHeader].ToString();
        if (!TusProtocol.TryParseMetadata(
                rawMetadata,
                effective.MaxFields,
                effective.MaxFieldBytes,
                out var fileName,
                out var fieldName,
                out var fields))
        {
            errorResult = Results.BadRequest(new { error = "InvalidUpload" });
            return false;
        }

        parsed = new ParsedCreateHeaders(uploadLength, fileName, fieldName, fields);
        errorResult = null;
        return true;
    }

    private static bool TryParsePatchHeaders(
        HttpContext context,
        out long expectedOffset,
        out TusChecksum? checksum,
        out IResult? errorResult)
    {
        expectedOffset = 0;
        checksum = null;
        if (!IsPatchContentType(context.Request.ContentType))
        {
            errorResult = Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            return false;
        }

        if (context.Request.Headers[TusProtocol.UploadOffsetHeader] is not { Count: 1 } offsetValues
            || !long.TryParse(offsetValues[0], NumberStyles.None, CultureInfo.InvariantCulture, out expectedOffset)
            || expectedOffset < 0)
        {
            errorResult = Results.BadRequest(new { error = "InvalidUploadOffset" });
            return false;
        }

        if (!TryParseOptionalChecksum(context, out checksum))
        {
            errorResult = Results.BadRequest(new { error = "InvalidChecksum" });
            return false;
        }

        errorResult = null;
        return true;
    }

    private static bool TryParseOptionalChecksum(
        HttpContext context,
        out TusChecksum? checksum)
    {
        checksum = null;
        if (context.Request.Headers[TusProtocol.UploadChecksumHeader] is not { Count: > 0 } checksumHeader)
        {
            return true;
        }

        return checksumHeader.Count == 1
               && TusProtocol.TryParseChecksum(checksumHeader[0]!, out checksum);
    }

    private static bool IsPatchContentType(string? contentType) =>
        string.Equals(
            contentType?.Split(';')[0].Trim(),
            TusProtocol.PatchContentType,
            StringComparison.OrdinalIgnoreCase);

    private static async Task<(TusUploadSession? Session, IResult? ErrorResult)> TryCreateSessionAsync(
        ITusUploadStore store,
        TusCreateSessionRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var session = await store.CreateAsync(request, cancellationToken).ConfigureAwait(false);
            return (session, null);
        }
        catch (UploadRejectedException error)
        {
            return (null, UploadEndpoints.ToResult(error));
        }
    }

    private static async Task<IResult> HandleInlineUploadAsync(
        TusRequestContext req,
        string userId,
        TusUploadSession session,
        Guid? operationId,
        UploadLimits effective)
    {
        ConfigureBodySize(req.Context, effective.MaxFileBytes);
        if (!TryParseOptionalChecksum(req.Context, out var checksum))
        {
            await req.Store.DeleteAsync(session.Id, CancellationToken.None).ConfigureAwait(false);
            return Results.BadRequest(new { error = "InvalidChecksum" });
        }

        var progress = TryCreateProgress(req.Context.RequestServices, userId, operationId);
        var receiveProgress = progress is null
            ? null
            : new TusReceivingProgress(progress, session.UploadLength, req.Context.RequestAborted);
        var (append, appendError) = await TryAppendAsync(
            req.Store,
            new TusAppendRequest(
                session.Id,
                userId,
                0,
                req.Context.Request.Body,
                req.Context.Request.ContentLength,
                checksum,
                receiveProgress),
            req.Context.RequestAborted).ConfigureAwait(false);
        if (appendError is not null)
        {
            await req.Store.DeleteAsync(session.Id, CancellationToken.None).ConfigureAwait(false);
            return appendError;
        }

        if (append!.Status == TusAppendStatus.ChecksumMismatch)
        {
            await req.Store.DeleteAsync(session.Id, CancellationToken.None).ConfigureAwait(false);
            return Results.StatusCode(460);
        }

        session = append.Session ?? session with { UploadOffset = append.NewOffset };
        if (session.UploadOffset == session.UploadLength)
        {
            var finalized = await FinalizeAsync(req, session, progress).ConfigureAwait(false);
            if (finalized.ErrorResult is not null)
            {
                return finalized.ErrorResult;
            }

            SetSessionHeaders(req.Context, session, includeLocation: true);
            SetReceiptHeaders(req.Context, finalized.Batch!);
            return Results.StatusCode(StatusCodes.Status201Created);
        }

        SetSessionHeaders(req.Context, session, includeLocation: true);
        return Results.StatusCode(StatusCodes.Status201Created);
    }

    private static async Task<(TusAppendResult? Append, IResult? ErrorResult)> TryAppendAsync(
        ITusUploadStore store,
        TusAppendRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var append = await store.AppendAsync(request, cancellationToken).ConfigureAwait(false);
            return (append, null);
        }
        catch (UploadRejectedException error)
        {
            return (null, UploadEndpoints.ToResult(error));
        }
        catch (BadHttpRequestException error)
        {
            return (null, Results.StatusCode(error.StatusCode));
        }
    }

    private static IResult? MapAppendFailure(
        HttpContext context,
        TusAppendResult append)
    {
        switch (append.Status)
        {
            case TusAppendStatus.NotFound:
                return Results.NotFound();
            case TusAppendStatus.Forbidden:
                return Results.Forbid();
            case TusAppendStatus.OffsetConflict:
                context.Response.Headers[TusProtocol.ResumableHeader] = TusProtocol.Version;
                context.Response.Headers[TusProtocol.UploadOffsetHeader] =
                    append.NewOffset.ToString(CultureInfo.InvariantCulture);
                return Results.Conflict();
            case TusAppendStatus.ChecksumMismatch:
                context.Response.Headers[TusProtocol.ResumableHeader] = TusProtocol.Version;
                return Results.StatusCode(460);
            default:
                return null;
        }
    }

    private static async Task<IResult> CompletePatchAsync(
        TusRequestContext req,
        TusUploadSession session,
        IUploadProgress? progress)
    {
        if (session.UploadOffset == session.UploadLength)
        {
            var finalized = await FinalizeAsync(req, session, progress).ConfigureAwait(false);
            if (finalized.ErrorResult is not null)
            {
                return finalized.ErrorResult;
            }

            SetSessionHeaders(req.Context, session, includeLocation: false);
            SetReceiptHeaders(req.Context, finalized.Batch!);
            return Results.NoContent();
        }

        SetSessionHeaders(req.Context, session, includeLocation: false);
        return Results.NoContent();
    }

    private static async Task<(UploadBatchResult? Batch, IResult? ErrorResult)> FinalizeAsync(
        TusRequestContext req,
        TusUploadSession session,
        IUploadProgress? progress)
    {
        var token = req.Context.RequestAborted;
        try
        {
            var batch = await req.Pipeline.RunAsync(
                async (
                    workspace,
                    ct) =>
                {
                    await using var partStream =
                        await req.Store.OpenReadAsync(session.Id, session.OwnerId, ct).ConfigureAwait(false);
                    var (_, writer) = workspace.CreateFile(new IncomingUpload(session.FieldName, session.FileName));
                    await using (writer)
                    {
                        await partStream.CopyToAsync(writer, ct).ConfigureAwait(false);
                    }

                    await UploadPipeline.ReportAsync(
                        progress,
                        new UploadProgress(UploadStage.Receiving, null, session.UploadLength, session.UploadLength),
                        ct).ConfigureAwait(false);
                    return session.Fields;
                },
                req.Target,
                req.ConfiguredLimits,
                progress,
                token).ConfigureAwait(false);

            await req.Store.DeleteAsync(session.Id, CancellationToken.None).ConfigureAwait(false);
            if (req.Options.OnCompletedAsync is not null)
            {
                await req.Options.OnCompletedAsync(req.Context, batch, token).ConfigureAwait(false);
            }

            return (batch, null);
        }
        catch (UploadRejectedException error)
        {
            // Keep session only on transient 503 capacity/scanner outages so the client can retry completion;
            // permanently rejected files (MIME, malware, too large, invalid) are deleted immediately.
            if (error.Error is not (UploadError.ScannerUnavailable or UploadError.Busy))
            {
                await req.Store.DeleteAsync(session.Id, CancellationToken.None).ConfigureAwait(false);
            }

            return (null, UploadEndpoints.ToResult(error));
        }
    }

    private static bool TryValidateResumableHeader(
        HttpContext context,
        out IResult? errorResult)
    {
        if (context.Request.Headers[TusProtocol.ResumableHeader] is { Count: 1 } values
            && string.Equals(values[0], TusProtocol.Version, StringComparison.Ordinal))
        {
            errorResult = null;
            return true;
        }

        context.Response.Headers[TusProtocol.VersionHeader] = TusProtocol.Version;
        errorResult = Results.StatusCode(StatusCodes.Status412PreconditionFailed);
        return false;
    }

    private static void SetSessionHeaders(
        HttpContext context,
        TusUploadSession session,
        bool includeLocation)
    {
        context.Response.Headers[TusProtocol.ResumableHeader] = TusProtocol.Version;
        context.Response.Headers[TusProtocol.UploadOffsetHeader] =
            session.UploadOffset.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers[TusProtocol.UploadExpiresHeader] =
            session.ExpiresAtUtc.ToString("R", CultureInfo.InvariantCulture);
        if (includeLocation)
        {
            var basePath = context.Request.PathBase.Add(context.Request.Path).Value?.TrimEnd('/') ?? string.Empty;
            context.Response.Headers.Location = $"{basePath}/{session.Id}";
        }
    }

    private static void SetReceiptHeaders(
        HttpContext context,
        UploadBatchResult batch)
    {
        if (batch.Files.Count > 0)
        {
            context.Response.Headers[TusProtocol.StorageIdHeader] = batch.Files[0].Storage.Id;
            context.Response.Headers[TusProtocol.MimeTypeHeader] = batch.Files[0].File.MimeType;
        }
    }

    private static Guid? TryParseUploadId(HttpContext context) =>
        context.Request.Headers["X-Upload-Id"] is { Count: 1 } ids
        && Guid.TryParseExact(ids[0], "D", out var id)
        && id != Guid.Empty
            ? id
            : null;

    private static IUploadProgress? TryCreateProgress(
        IServiceProvider services,
        string userId,
        Guid? operationId) =>
        operationId is { } id
        && services.GetService<IUploadProgressNotifier>() is { } notifier
            ? notifier.ForUser(userId, id)
            : null;

    private static void ConfigureBodySize(
        HttpContext context,
        long maxBytes)
    {
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodyLimit)
        {
            bodyLimit.MaxRequestBodySize = maxBytes;
        }
    }

    private sealed record TusRequestContext(
        HttpContext Context,
        ITusUploadStore Store,
        UploadPipeline Pipeline,
        IUploadStorage Target,
        UploadLimits ConfiguredLimits,
        TusUploadEndpointOptions Options);

    private sealed record ParsedCreateHeaders(
        long UploadLength,
        string FileName,
        string FieldName,
        IReadOnlyList<UploadField> Fields);

    private sealed class TusReceivingProgress(
        IUploadProgress sink,
        long totalBytes,
        CancellationToken token) : IProgress<long>
    {
        private int _lastPercentage = -1;

        public void Report(long value)
        {
            var clamped = Math.Min(value, Math.Max(0, totalBytes - 1));
            var percentage = totalBytes > 0 ? (int)((Int128)clamped * 100 / totalBytes) : 0;
            if (percentage <= _lastPercentage)
            {
                return;
            }

            _lastPercentage = percentage;
            var reportTask = UploadPipeline.ReportAsync(
                sink,
                new UploadProgress(UploadStage.Receiving, null, clamped, totalBytes),
                token);
            if (reportTask.IsCompletedSuccessfully)
            {
                reportTask.GetAwaiter().GetResult();
            }
            else
            {
                _ = ObserveReportAsync(reportTask);
            }
        }

        private static async Task ObserveReportAsync(ValueTask reportTask)
        {
            try
            {
                await reportTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Best-effort receiving progress updates may race with request cancellation.
            }
        }
    }
}
