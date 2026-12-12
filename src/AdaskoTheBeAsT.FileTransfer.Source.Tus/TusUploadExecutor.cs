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
        if (!TryValidateResumableHeader(context, out var versionError))
        {
            return versionError!;
        }

        if (context.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 } userId)
        {
            return Results.Forbid();
        }

        var services = context.RequestServices;
        var store = services.GetRequiredKeyedService<ITusUploadStore>(options.StoreName);
        var pipeline = services.GetRequiredKeyedService<UploadPipeline>(options.PipelineName);
        var target = services.GetRequiredKeyedService<IUploadStorage>(options.TargetName);
        var effective = pipeline.EffectiveLimits(configuredLimits);

        if (context.Request.Headers[TusProtocol.UploadLengthHeader] is not { Count: 1 } lengthValues
            || !long.TryParse(lengthValues[0], NumberStyles.None, CultureInfo.InvariantCulture, out var uploadLength)
            || uploadLength <= 0)
        {
            return Results.BadRequest(new { error = "InvalidUpload" });
        }

        if (uploadLength > effective.MaxFileBytes)
        {
            return UploadEndpoints.ToResult(
                new UploadRejectedException(UploadError.TooLarge, "Upload-Length exceeds the allowed maximum."));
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
            return Results.BadRequest(new { error = "InvalidUpload" });
        }

        var operationId = TryParseUploadId(context);
        TusUploadSession session;
        try
        {
            session = await store.CreateAsync(
                new TusCreateSessionRequest(
                    userId,
                    fileName,
                    fieldName,
                    uploadLength,
                    options.SessionExpiration,
                    fields,
                    operationId),
                context.RequestAborted).ConfigureAwait(false);
        }
        catch (UploadRejectedException error)
        {
            return UploadEndpoints.ToResult(error);
        }

        var isInlineUpload = string.Equals(
            context.Request.ContentType?.Split(';')[0].Trim(),
            TusProtocol.PatchContentType,
            StringComparison.OrdinalIgnoreCase);

        if (isInlineUpload)
        {
            ConfigureBodySize(context, effective.MaxFileBytes);
            TusChecksum? checksum = null;
            if (context.Request.Headers[TusProtocol.UploadChecksumHeader] is { Count: > 0 } checksumHeader)
            {
                if (checksumHeader.Count != 1 || !TusProtocol.TryParseChecksum(checksumHeader[0]!, out checksum))
                {
                    await store.DeleteAsync(session.Id, CancellationToken.None).ConfigureAwait(false);
                    return Results.BadRequest(new { error = "InvalidChecksum" });
                }
            }

            var progress = TryCreateProgress(services, userId, operationId);
            var receiveProgress = progress is null
                ? null
                : new TusReceivingProgress(progress, session.UploadLength, context.RequestAborted);
            TusAppendResult append;
            try
            {
                append = await store.AppendAsync(
                    session.Id,
                    userId,
                    0,
                    context.Request.Body,
                    context.Request.ContentLength,
                    checksum,
                    receiveProgress,
                    context.RequestAborted).ConfigureAwait(false);
            }
            catch (UploadRejectedException error)
            {
                await store.DeleteAsync(session.Id, CancellationToken.None).ConfigureAwait(false);
                return UploadEndpoints.ToResult(error);
            }
            catch (BadHttpRequestException error)
            {
                await store.DeleteAsync(session.Id, CancellationToken.None).ConfigureAwait(false);
                return Results.StatusCode(error.StatusCode);
            }

            if (append.Status == TusAppendStatus.ChecksumMismatch)
            {
                await store.DeleteAsync(session.Id, CancellationToken.None).ConfigureAwait(false);
                return Results.StatusCode(460);
            }

            session = append.Session ?? session with { UploadOffset = append.NewOffset };
            if (session.UploadOffset == session.UploadLength)
            {
                var finalized = await FinalizeAsync(
                    context,
                    store,
                    pipeline,
                    target,
                    session,
                    configuredLimits,
                    options,
                    progress).ConfigureAwait(false);
                if (finalized.ErrorResult is not null)
                {
                    return finalized.ErrorResult;
                }

                SetSessionHeaders(context, session, includeLocation: true);
                SetReceiptHeaders(context, finalized.Batch!);
                return Results.StatusCode(StatusCodes.Status201Created);
            }
        }

        SetSessionHeaders(context, session, includeLocation: true);
        return Results.StatusCode(StatusCodes.Status201Created);
    }

    public async Task<IResult> HandleHeadAsync(
        HttpContext context,
        TusUploadEndpointOptions options,
        string uploadId)
    {
        if (!TryValidateResumableHeader(context, out var versionError))
        {
            return versionError!;
        }

        if (context.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 } userId)
        {
            return Results.Forbid();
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
        if (!TryValidateResumableHeader(context, out var versionError))
        {
            return versionError!;
        }

        if (context.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 } userId)
        {
            return Results.Forbid();
        }

        if (!string.Equals(
                context.Request.ContentType?.Split(';')[0].Trim(),
                TusProtocol.PatchContentType,
                StringComparison.OrdinalIgnoreCase))
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        if (context.Request.Headers[TusProtocol.UploadOffsetHeader] is not { Count: 1 } offsetValues
            || !long.TryParse(offsetValues[0], NumberStyles.None, CultureInfo.InvariantCulture, out var expectedOffset)
            || expectedOffset < 0)
        {
            return Results.BadRequest(new { error = "InvalidUploadOffset" });
        }

        TusChecksum? checksum = null;
        if (context.Request.Headers[TusProtocol.UploadChecksumHeader] is { Count: > 0 } checksumHeader)
        {
            if (checksumHeader.Count != 1 || !TusProtocol.TryParseChecksum(checksumHeader[0]!, out checksum))
            {
                return Results.BadRequest(new { error = "InvalidChecksum" });
            }
        }

        var services = context.RequestServices;
        var store = services.GetRequiredKeyedService<ITusUploadStore>(options.StoreName);
        var pipeline = services.GetRequiredKeyedService<UploadPipeline>(options.PipelineName);
        var target = services.GetRequiredKeyedService<IUploadStorage>(options.TargetName);
        var effective = pipeline.EffectiveLimits(configuredLimits);
        ConfigureBodySize(context, effective.MaxFileBytes);

        var existing = await store.GetAsync(uploadId, context.RequestAborted).ConfigureAwait(false);
        if (existing is null)
        {
            return Results.NotFound();
        }

        if (!string.Equals(existing.OwnerId, userId, StringComparison.Ordinal))
        {
            return Results.Forbid();
        }

        var operationId = TryParseUploadId(context) ?? existing.OperationId;
        var progress = TryCreateProgress(services, userId, operationId);
        var receiveProgress = progress is null
            ? null
            : new TusReceivingProgress(progress, existing.UploadLength, context.RequestAborted);

        TusAppendResult append;
        try
        {
            append = await store.AppendAsync(
                uploadId,
                userId,
                expectedOffset,
                context.Request.Body,
                context.Request.ContentLength,
                checksum,
                receiveProgress,
                context.RequestAborted).ConfigureAwait(false);
        }
        catch (UploadRejectedException error)
        {
            return UploadEndpoints.ToResult(error);
        }
        catch (BadHttpRequestException error)
        {
            return Results.StatusCode(error.StatusCode);
        }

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
        }

        var session = append.Session!;
        if (session.UploadOffset == session.UploadLength)
        {
            var finalized = await FinalizeAsync(
                context,
                store,
                pipeline,
                target,
                session,
                configuredLimits,
                options,
                progress).ConfigureAwait(false);
            if (finalized.ErrorResult is not null)
            {
                return finalized.ErrorResult;
            }

            SetSessionHeaders(context, session, includeLocation: false);
            SetReceiptHeaders(context, finalized.Batch!);
            return Results.NoContent();
        }

        SetSessionHeaders(context, session, includeLocation: false);
        return Results.NoContent();
    }

    public async Task<IResult> HandleDeleteAsync(
        HttpContext context,
        TusUploadEndpointOptions options,
        string uploadId)
    {
        if (!TryValidateResumableHeader(context, out var versionError))
        {
            return versionError!;
        }

        if (context.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 } userId)
        {
            return Results.Forbid();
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

    private static async Task<(UploadBatchResult? Batch, IResult? ErrorResult)> FinalizeAsync(
        HttpContext context,
        ITusUploadStore store,
        UploadPipeline pipeline,
        IUploadStorage target,
        TusUploadSession session,
        UploadLimits configuredLimits,
        TusUploadEndpointOptions options,
        IUploadProgress? progress)
    {
        var token = context.RequestAborted;
        try
        {
            var batch = await pipeline.RunAsync(
                async (
                    workspace,
                    ct) =>
                {
                    await using var partStream =
                        await store.OpenReadAsync(session.Id, session.OwnerId, ct).ConfigureAwait(false);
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
                target,
                configuredLimits,
                progress,
                token).ConfigureAwait(false);

            await store.DeleteAsync(session.Id, CancellationToken.None).ConfigureAwait(false);
            if (options.OnCompletedAsync is not null)
            {
                await options.OnCompletedAsync(context, batch, token).ConfigureAwait(false);
            }

            return (batch, null);
        }
        catch (UploadRejectedException error)
        {
            // Keep session only on transient 503 capacity/scanner outages so the client can retry completion;
            // permanently rejected files (MIME, malware, too large, invalid) are deleted immediately.
            if (error.Error is not (UploadError.ScannerUnavailable or UploadError.Busy))
            {
                await store.DeleteAsync(session.Id, CancellationToken.None).ConfigureAwait(false);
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
            _ = UploadPipeline.ReportAsync(
                sink,
                new UploadProgress(UploadStage.Receiving, null, clamped, totalBytes),
                token);
        }
    }
}
