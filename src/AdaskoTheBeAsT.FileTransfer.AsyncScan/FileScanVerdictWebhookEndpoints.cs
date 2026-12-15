using System.Globalization;
using System.Text.Json;
using AdaskoTheBeAsT.FileScan.Contracts;
using AdaskoTheBeAsT.Messaging.Webhook;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AdaskoTheBeAsT.FileTransfer.AsyncScan;

/// <summary>Minimal API endpoints for receiving HMAC-authenticated <see cref="ScanJobResult"/> verdicts via HTTPS webhook.</summary>
public static class FileScanVerdictWebhookEndpoints
{
    /// <summary>
    /// Maps an HMAC-SHA256 verified webhook endpoint compatible with Layer 0 <see cref="WebhookHmacSigner"/>
    /// (<c>X-Messaging-Timestamp</c> + <c>X-Messaging-Signature-256</c>) with replay-window enforcement.
    /// </summary>
    public static RouteHandlerBuilder MapFileScanVerdictWebhook(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        Action<FileScanVerdictWebhookOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new FileScanVerdictWebhookOptions();
        configure(options);
        return endpoints.MapFileScanVerdictWebhook(pattern, options);
    }

    /// <summary>Maps an HMAC-SHA256 verified verdict webhook endpoint.</summary>
    public static RouteHandlerBuilder MapFileScanVerdictWebhook(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        FileScanVerdictWebhookOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        return endpoints.MapPost(
            pattern,
            (
                HttpContext context,
                IFileScanVerdictProcessor processor,
                TimeProvider? timeProvider) => HandleWebhookAsync(context, processor, timeProvider, options));
    }

    private static async Task<IResult> HandleWebhookAsync(
        HttpContext context,
        IFileScanVerdictProcessor processor,
        TimeProvider? timeProvider,
        FileScanVerdictWebhookOptions options)
    {
        if (context.Request.ContentLength > options.MaxBodyBytes)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        if (!TryValidateWebhookHeaders(
                context.Request,
                options,
                timeProvider,
                out var timestampHeader,
                out var signatureHeader))
        {
            return Results.Unauthorized();
        }

        var bodyBytes = await ReadBoundedBodyAsync(
            context.Request.Body,
            options.MaxBodyBytes,
            context.RequestAborted).ConfigureAwait(false);
        if (bodyBytes is null)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        if (!WebhookHmacSigner.Verify(options.Secret, timestampHeader, bodyBytes, signatureHeader))
        {
            return Results.Unauthorized();
        }

        var (verdict, payloadError) = DeserializeVerdict(bodyBytes);
        if (payloadError is not null)
        {
            return payloadError;
        }

        var outcome = await processor.ProcessVerdictAsync(verdict!, context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(
            new
            {
                jobId = verdict!.JobId,
                outcome = outcome.ToString(),
            });
    }

    private static bool TryValidateWebhookHeaders(
        HttpRequest request,
        FileScanVerdictWebhookOptions options,
        TimeProvider? timeProvider,
        out string timestampHeader,
        out string signatureHeader)
    {
        timestampHeader = string.Empty;
        signatureHeader = string.Empty;

        if (!TryGetSingleNonEmptyHeader(request, options.TimestampHeaderName, out var rawTimestamp)
            || !TryGetSingleNonEmptyHeader(request, options.SignatureHeaderName, out var rawSignature))
        {
            return false;
        }

        if (!long.TryParse(rawTimestamp, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unixSeconds))
        {
            return false;
        }

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow();
        if (Math.Abs(now.ToUnixTimeSeconds() - unixSeconds) > options.MaxClockSkew.TotalSeconds)
        {
            return false;
        }

        timestampHeader = rawTimestamp;
        signatureHeader = rawSignature;
        return true;
    }

    private static bool TryGetSingleNonEmptyHeader(
        HttpRequest request,
        string headerName,
        out string value)
    {
        if (request.Headers.TryGetValue(headerName, out var values)
            && values.Count == 1
            && !string.IsNullOrWhiteSpace(values[0]))
        {
            value = values[0]!.Trim();
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static (ScanJobResult? Verdict, IResult? Error) DeserializeVerdict(byte[] bodyBytes)
    {
        try
        {
            var verdict = JsonSerializer.Deserialize(bodyBytes, FileScanJsonSerializerContext.Default.ScanJobResult);
            return verdict is null
                ? (null, Results.BadRequest(new { error = "EmptyVerdictPayload" }))
                : (verdict, null);
        }
        catch (JsonException)
        {
            return (null, Results.BadRequest(new { error = "InvalidVerdictPayload" }));
        }
    }

    private static async Task<byte[]?> ReadBoundedBodyAsync(
        Stream body,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        long total = 0;

        while (true)
        {
            var read = await body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return buffer.ToArray();
            }

            total += read;
            if (total > maxBytes)
            {
                return null;
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }
}
