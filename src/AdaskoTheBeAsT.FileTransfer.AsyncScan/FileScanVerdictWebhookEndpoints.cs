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
            async (
                HttpContext context,
                IFileScanVerdictProcessor processor,
                TimeProvider? timeProvider) =>
            {
                if (context.Request.ContentLength > options.MaxBodyBytes)
                {
                    return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                }

                if (!context.Request.Headers.TryGetValue(options.TimestampHeaderName, out var timestampValues)
                    || timestampValues.Count != 1
                    || string.IsNullOrWhiteSpace(timestampValues[0])
                    || !context.Request.Headers.TryGetValue(options.SignatureHeaderName, out var signatureValues)
                    || signatureValues.Count != 1
                    || string.IsNullOrWhiteSpace(signatureValues[0]))
                {
                    return Results.Unauthorized();
                }

                var timestampHeader = timestampValues[0]!.Trim();
                var signatureHeader = signatureValues[0]!.Trim();
                if (!long.TryParse(
                        timestampHeader,
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var unixSeconds))
                {
                    return Results.Unauthorized();
                }

                var now = (timeProvider ?? TimeProvider.System).GetUtcNow();
                var skewSeconds = Math.Abs(now.ToUnixTimeSeconds() - unixSeconds);
                if (skewSeconds > options.MaxClockSkew.TotalSeconds)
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

                ScanJobResult? verdict;
                try
                {
                    verdict = JsonSerializer.Deserialize(
                        bodyBytes,
                        FileScanJsonSerializerContext.Default.ScanJobResult);
                }
                catch (JsonException)
                {
                    return Results.BadRequest(new { error = "InvalidVerdictPayload" });
                }

                if (verdict is null)
                {
                    return Results.BadRequest(new { error = "EmptyVerdictPayload" });
                }

                var outcome = await processor.ProcessVerdictAsync(verdict, context.RequestAborted)
                    .ConfigureAwait(false);
                return Results.Ok(
                    new
                    {
                        jobId = verdict.JobId,
                        outcome = outcome.ToString()
                    });
            });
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

            buffer.Write(chunk, 0, read);
        }
    }
}
