using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using UploadApi.Options;
using UploadApi.Security;

namespace UploadApi.Extensions;

internal static class RateLimitingExtensions
{
    public static RateLimiterSettings AddUploadApiRateLimiting(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services
            .AddOptions<RateLimiterSettings>()
            .BindConfiguration(RateLimiterSettings.SectionName)
            .Validate(
                IsValidRateLimiterSettings,
                "RateLimiter settings must have positive PermitLimit, WindowSeconds, and Upload.ConcurrencyLimit, and non-negative QueueLimit.")
            .ValidateOnStart();

        var settings = new RateLimiterSettings();
        builder.Configuration.GetSection(RateLimiterSettings.SectionName).Bind(settings);

        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = static (
                rejectedContext,
                _) => HandleRateLimitRejectedAsync(rejectedContext);

            options.AddPolicy(
                UploadApiSecurityConstants.UploadRateLimitPolicy,
                static httpContext => CreateUploadPartitionLimiter(
                    httpContext,
                    httpContext.RequestServices.GetRequiredService<IOptions<RateLimiterSettings>>().Value));

            options.AddPolicy(
                UploadApiSecurityConstants.SessionRateLimitPolicy,
                static httpContext => CreateSessionPartitionLimiter(
                    httpContext,
                    httpContext.RequestServices.GetRequiredService<IOptions<RateLimiterSettings>>().Value));
        });

        return settings;
    }

    internal static bool IsValidRateLimiterSettings(RateLimiterSettings settings) =>
        settings.Upload.PermitLimit > 0
        && settings.Upload.WindowSeconds > 0
        && settings.Upload.ConcurrencyLimit > 0
        && settings.Upload.QueueLimit >= 0
        && settings.Session.PermitLimit > 0
        && settings.Session.WindowSeconds > 0
        && settings.Session.QueueLimit >= 0;

    internal static string ResolvePartitionKey(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        // Partition by authenticated subject first, falling back to RemoteIpAddress
        // (normalized by UseForwardedHeaders only for explicitly configured proxies).
        if (httpContext.User.Identity?.IsAuthenticated == true)
        {
            var userId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!string.IsNullOrWhiteSpace(userId))
            {
                return $"sub:{userId.Trim()}";
            }
        }

        var remoteIp = httpContext.Connection.RemoteIpAddress?.ToString();
        return !string.IsNullOrWhiteSpace(remoteIp)
            ? $"ip:{remoteIp}"
            : "ip:unknown";
    }

    internal static RateLimitPartition<string> CreateUploadPartitionLimiter(
        HttpContext httpContext,
        RateLimiterSettings settings)
    {
        if (!settings.Enabled)
        {
            return RateLimitPartition.GetNoLimiter("disabled");
        }

        var partitionKey = ResolvePartitionKey(httpContext);
        var rule = settings.Upload;
        return RateLimitPartition.Get(
            $"upload:{partitionKey}",
            _ => new CompositeUploadRateLimiter(rule));
    }

    internal static RateLimitPartition<string> CreateSessionPartitionLimiter(
        HttpContext httpContext,
        RateLimiterSettings settings)
    {
        if (!settings.Enabled)
        {
            return RateLimitPartition.GetNoLimiter("disabled");
        }

        var remoteIp = httpContext.Connection.RemoteIpAddress?.ToString();
        var partitionKey = !string.IsNullOrWhiteSpace(remoteIp) ? $"ip:{remoteIp}" : "ip:unknown";
        var rule = settings.Session;
        return RateLimitPartition.GetFixedWindowLimiter(
            $"session:{partitionKey}",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = rule.PermitLimit,
                Window = TimeSpan.FromSeconds(rule.WindowSeconds),
                QueueLimit = rule.QueueLimit,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                AutoReplenishment = true,
            });
    }

    private static async ValueTask HandleRateLimitRejectedAsync(OnRejectedContext context)
    {
        var httpContext = context.HttpContext;
        if (httpContext.Response.HasStarted)
        {
            return;
        }

        var retryAfterSeconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
            : 60;

        httpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        httpContext.Response.Headers[HeaderNames.RetryAfter] =
            retryAfterSeconds.ToString(CultureInfo.InvariantCulture);

        var logger = httpContext.RequestServices
            .GetService<ILoggerFactory>()
            ?.CreateLogger(typeof(RateLimitingExtensions));
        if (logger is not null)
        {
            UploadApiLogMessages.LogRateLimitRejected(
                logger,
                LogEntrySanitizer.Sanitize(httpContext.GetEndpoint()?.DisplayName),
                LogEntrySanitizer.Sanitize(ResolvePartitionKey(httpContext)),
                LogEntrySanitizer.Sanitize(httpContext.Request.Path.Value));
        }

        var problemDetailsService = httpContext.RequestServices.GetService<IProblemDetailsService>();
        if (problemDetailsService is not null)
        {
            var written = await problemDetailsService.TryWriteAsync(
                    new ProblemDetailsContext
                    {
                        HttpContext = httpContext,
                        ProblemDetails = new ProblemDetails
                        {
                            Status = StatusCodes.Status429TooManyRequests,
                            Title = "Too many requests.",
                            Detail = "Rate limit exceeded. Retry after the interval specified in Retry-After.",
                        },
                    })
                .ConfigureAwait(false);
            if (written)
            {
                return;
            }
        }

        await TypedResults.Problem(
                detail: "Rate limit exceeded. Retry after the interval specified in Retry-After.",
                statusCode: StatusCodes.Status429TooManyRequests,
                title: "Too many requests.")
            .ExecuteAsync(httpContext)
            .ConfigureAwait(false);
    }

    internal sealed class CompositeUploadRateLimiter(UploadRateLimitRule rule) : RateLimiter
    {
        private readonly FixedWindowRateLimiter _windowLimiter = new(
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = rule.PermitLimit,
                Window = TimeSpan.FromSeconds(rule.WindowSeconds),
                QueueLimit = 0,
                AutoReplenishment = true,
            });

        private readonly ConcurrencyLimiter _concurrencyLimiter = new(
            new ConcurrencyLimiterOptions
            {
                PermitLimit = rule.ConcurrencyLimit,
                QueueLimit = rule.QueueLimit,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            });

        public override TimeSpan? IdleDuration => _windowLimiter.IdleDuration;

        public override RateLimiterStatistics? GetStatistics() => _windowLimiter.GetStatistics();

        protected override RateLimitLease AttemptAcquireCore(int permitCount)
        {
            var windowLease = _windowLimiter.AttemptAcquire(permitCount);
            if (!windowLease.IsAcquired)
            {
                return windowLease;
            }

            var concurrencyLease = _concurrencyLimiter.AttemptAcquire(permitCount);
            if (!concurrencyLease.IsAcquired)
            {
                windowLease.Dispose();
                return concurrencyLease;
            }

            return new CompositeLease(windowLease, concurrencyLease);
        }

        protected override async ValueTask<RateLimitLease> AcquireAsyncCore(
            int permitCount,
            CancellationToken cancellationToken)
        {
            var windowLease = await _windowLimiter.AcquireAsync(permitCount, cancellationToken).ConfigureAwait(false);
            if (!windowLease.IsAcquired)
            {
                return windowLease;
            }

            var transferred = false;
            try
            {
                var concurrencyLease = await _concurrencyLimiter
                    .AcquireAsync(permitCount, cancellationToken)
                    .ConfigureAwait(false);
                if (!concurrencyLease.IsAcquired)
                {
                    return concurrencyLease;
                }

                var composite = new CompositeLease(windowLease, concurrencyLease);
                transferred = true;
                return composite;
            }
            finally
            {
                if (!transferred)
                {
                    windowLease.Dispose();
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _concurrencyLimiter.Dispose();
                _windowLimiter.Dispose();
            }

            base.Dispose(disposing);
        }

        protected override async ValueTask DisposeAsyncCore()
        {
            await _concurrencyLimiter.DisposeAsync().ConfigureAwait(false);
            await _windowLimiter.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsyncCore().ConfigureAwait(false);
        }

        private sealed class CompositeLease(
            RateLimitLease first,
            RateLimitLease second) : RateLimitLease
        {
            public override bool IsAcquired => first.IsAcquired && second.IsAcquired;

            public override IEnumerable<string> MetadataNames => first.MetadataNames;

            public override bool TryGetMetadata(
                string metadataName,
                out object? metadata) =>
                first.TryGetMetadata(metadataName, out metadata)
                || second.TryGetMetadata(metadataName, out metadata);

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    second.Dispose();
                    first.Dispose();
                }

                base.Dispose(disposing);
            }
        }
    }
}
