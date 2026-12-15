using System.Buffers;
using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

/// <summary>Streams stored files directly to an ASP.NET Core <see cref="HttpResponse"/> without buffering.</summary>
public interface IHttpDownloadExecutor
{
    /// <summary>Streams the requested stored file to <paramref name="context"/> with security headers and RFC 9110 range support.</summary>
    Task ExecuteAsync(
        HttpContext context,
        DownloadExecutionOptions options,
        IProgress<long>? progress = null,
        CancellationToken cancellationToken = default);
}

internal sealed class HttpDownloadExecutor : IHttpDownloadExecutor
{
    private const int BufferSize = 64 * 1024;

    public async Task ExecuteAsync(
        HttpContext context,
        DownloadExecutionOptions options,
        IProgress<long>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.TargetName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Id);

        var storage = ResolveStorage(context.RequestServices, options.TargetName);

        var (token, linked) = ResolveEffectiveToken(cancellationToken, context.RequestAborted);
        using (linked)
        {
            var isHead = HttpMethods.IsHead(context.Request.Method);
            var download = await OpenDownloadAsync(storage, context.Request, options, isHead, token)
                .ConfigureAwait(false);

            await using (download.ConfigureAwait(false))
            {
                if (ApplyMetadataHeadersAndCheckNotModified(context, options, download))
                {
                    return;
                }

                ApplyPayloadHeadersAndStatus(context.Response, options, download);
                if (isHead)
                {
                    return;
                }

                context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
                await StreamToResponseAsync(download.Content, context.Response.Body, progress, token)
                    .ConfigureAwait(false);
            }
        }
    }

    private static (CancellationToken Token, CancellationTokenSource? Linked) ResolveEffectiveToken(
        CancellationToken cancellationToken,
        CancellationToken requestAborted)
    {
        if (cancellationToken.CanBeCanceled && requestAborted.CanBeCanceled && cancellationToken != requestAborted)
        {
            var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, requestAborted);
            return (linked.Token, linked);
        }

        return (cancellationToken.CanBeCanceled ? cancellationToken : requestAborted, null);
    }

    private static async Task<DownloadResult> OpenDownloadAsync(
        IDownloadStorage storage,
        HttpRequest request,
        DownloadExecutionOptions options,
        bool isHead,
        CancellationToken token)
    {
        var requestedRange = options.EnableRangeProcessing && !isHead
            ? DownloadHttpHeaderHelper.ParseSingleByteRange(request)
            : null;
        var ifRangeTag = requestedRange.HasValue
            ? DownloadHttpHeaderHelper.ParseIfRangeEntityTag(request)
            : null;
        var effectiveIfMatch = options.IfMatch ?? DownloadHttpHeaderHelper.ParseIfMatch(request);

        try
        {
            return await OpenWithRangeFallbackAsync(
                storage,
                options.Id,
                requestedRange,
                ifRangeTag,
                effectiveIfMatch,
                token).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            throw new DownloadFailedException(DownloadError.InvalidRequest, "Invalid file identifier.", ex);
        }
    }

    private static bool ApplyMetadataHeadersAndCheckNotModified(
        HttpContext context,
        DownloadExecutionOptions options,
        DownloadResult download)
    {
        var formattedETag = DownloadHttpHeaderHelper.FormatEntityTag(download.Version);
        var response = context.Response;

        response.Headers.XContentTypeOptions = "nosniff";
        if (!string.IsNullOrWhiteSpace(options.CacheControl))
        {
            response.Headers.CacheControl = options.CacheControl;
        }

        if (formattedETag is not null)
        {
            response.Headers.ETag = formattedETag.ToString();
        }

        if (download.LastModified is { } lastModified)
        {
            response.GetTypedHeaders().LastModified = lastModified;
        }

        if (formattedETag is not null &&
            DownloadHttpHeaderHelper.MatchesIfNoneMatch(context.Request, formattedETag))
        {
            response.StatusCode = StatusCodes.Status304NotModified;
            return true;
        }

        return false;
    }

    private static void ApplyPayloadHeadersAndStatus(
        HttpResponse response,
        DownloadExecutionOptions options,
        DownloadResult download)
    {
        response.ContentType = DownloadHttpHeaderHelper.SanitizeContentType(
            options.ContentType ?? download.ContentType);
        response.Headers.ContentDisposition = DownloadHttpHeaderHelper.BuildContentDisposition(
            options.FileName,
            options.Inline);
        response.Headers.AcceptRanges = options.EnableRangeProcessing && download.SupportsRange ? "bytes" : "none";

        if (download.ContentRange is { } contentRange)
        {
            response.StatusCode = StatusCodes.Status206PartialContent;
            response.Headers.ContentRange = string.Create(
                CultureInfo.InvariantCulture,
                $"bytes {contentRange.From}-{contentRange.To}/{contentRange.TotalLength}");
            response.ContentLength = contentRange.Length;
            return;
        }

        response.StatusCode = StatusCodes.Status200OK;
        if (download.Length.HasValue)
        {
            response.ContentLength = download.Length.Value;
        }
    }

    private static async Task<DownloadResult> OpenWithRangeFallbackAsync(
        IDownloadStorage storage,
        string id,
        DownloadRange? requestedRange,
        string? ifRangeTag,
        string? effectiveIfMatch,
        CancellationToken token)
    {
        if (requestedRange.HasValue && ifRangeTag is not null && effectiveIfMatch is null)
        {
            try
            {
                return await storage.OpenReadAsync(
                    new DownloadRequest(id, requestedRange, ifRangeTag),
                    token).ConfigureAwait(false);
            }
            catch (DownloadFailedException ex) when (ex.Error is DownloadError.PreconditionFailed
                                                         or DownloadError.UnsupportedRange)
            {
                // RFC 9110 §13.1.5: If-Range mismatch falls back to a full 200 OK representation.
                return await storage.OpenReadAsync(new DownloadRequest(id), token).ConfigureAwait(false);
            }
        }

        try
        {
            return await storage.OpenReadAsync(
                new DownloadRequest(id, requestedRange, effectiveIfMatch),
                token).ConfigureAwait(false);
        }
        catch (DownloadFailedException ex) when (requestedRange.HasValue && ex.Error == DownloadError.UnsupportedRange)
        {
            // RFC 9110 §14.2: a target that does not support ranges serves the full 200 OK representation.
            return await storage.OpenReadAsync(
                new DownloadRequest(id, Range: null, IfMatch: effectiveIfMatch),
                token).ConfigureAwait(false);
        }
    }

    private static IDownloadStorage ResolveStorage(
        IServiceProvider services,
        string targetName) =>
        services.GetKeyedService<IDownloadStorage>(targetName)
        ?? throw new InvalidOperationException(
            $"No download target ({nameof(IDownloadStorage)}) is registered with the name '{targetName}'.");

    private static async Task StreamToResponseAsync(
        Stream source,
        Stream destination,
        IProgress<long>? progress,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long written = 0;
            while (await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false) is > 0
                   and var count)
            {
                await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                written += count;
                progress?.Report(written);
            }

            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }
}
