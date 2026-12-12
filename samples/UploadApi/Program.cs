using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using AdaskoTheBeAsT.FileScan.Engine.ClamAV;
using AdaskoTheBeAsT.FileScan.Engine.Composite;
using AdaskoTheBeAsT.FileScan.Engine.YaraX.Remote;
using AdaskoTheBeAsT.FileTransfer;
using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using AdaskoTheBeAsT.FileTransfer.Scanner.FileScan;
using AdaskoTheBeAsT.FileTransfer.Source.Multipart;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.Timeouts;
using UploadApi.Extensions;
using UploadApi.Middleware;
using UploadApi.Options;
using UploadApi.Security;

namespace UploadApi;

public class Program
{
    private const string PipelineName = "demo";
    private const long MaximumFileBytes = 25L * 1024 * 1024;

    protected Program()
    {
    }

    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.ConfigureUploadApiKestrel();
        var forwardedHeadersSettings = builder.AddUploadApiForwardedHeaders();
        var corsSettings = builder.AddUploadApiCors();
        var rateLimiterSettings = builder.AddUploadApiRateLimiting();

        builder.Services
            .AddOptions<HttpsSettings>()
            .BindConfiguration(HttpsSettings.SectionName);

        var timeoutsSettings = new RequestTimeoutsSettings();
        builder.Configuration.GetSection(RequestTimeoutsSettings.SectionName).Bind(timeoutsSettings);

        ConfigureJsonAndProblemDetails(builder);
        ConfigureRequestTimeouts(builder, timeoutsSettings);

        builder.Services.AddExceptionHandler<GlobalFallbackExceptionHandler>();

        var fileScanUrl = builder.Configuration["Uploads:FileScanUrl"];
        var clamHost = builder.Configuration["Uploads:ClamAvHost"] ?? "127.0.0.1";
        var clamPort = builder.Configuration.GetValue("Uploads:ClamAvPort", 3310);
        var yaraXUrl = builder.Configuration["Uploads:YaraXUrl"] ?? "http://127.0.0.1:8080";

        ConfigureAuthenticationAndAuthorization(builder);

        if (string.IsNullOrWhiteSpace(fileScanUrl))
        {
            builder.Services.AddFileScanClamAvEngine(clam =>
            {
                clam.Host = clamHost;
                clam.Port = clamPort;
                clam.MaximumFileBytes = MaximumFileBytes;
            });
            builder.Services.AddFileScanYaraXRemoteHttpEngine(
                yara => yara.Url = yaraXUrl,
                engine => engine.MaximumFileBytes = MaximumFileBytes);
            builder.Services.AddFileScanCompositeEngine();
        }

        builder.Services.AddHealthChecks()
            .AddCheck<StorageDirectoriesHealthCheck>("storage_workspace", tags: ["ready"]);

        builder.Services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddAsyncUploadProcessing()
            .AddStaging(
                "shared",
                sp => new UploadStagingOptions
                {
                    Directory = Path.Combine(ResolveDataRoot(sp), "staging"),
                })
            .AddBufferedFormSource("form")
            .AddStreamingMultipartSource("stream")
            .AddPipeline(
                PipelineName,
                p =>
                {
                    p.UseStaging("shared")
                        .AllowMimeTypes("text/plain", "image/png", "application/pdf")
                        .RequireMimeExtensionMatch()
                        .UseLibmagicMimeDetector();

                    if (!string.IsNullOrWhiteSpace(fileScanUrl))
                    {
                        p.UseFileScanScanner(
                            new FileScanUploadScannerOptions
                            {
                                Url = fileScanUrl,
                                MaximumFileBytes = MaximumFileBytes,
                            });
                    }
                    else
                    {
                        p.UseFileScanEngine(
                            new FileScanEngineUploadScannerOptions
                            {
                                MaximumFileBytes = MaximumFileBytes,
                            });
                    }
                })
            .AddDirectoryTarget("quarantine", sp => Path.Combine(ResolveDataRoot(sp), "quarantine"))
            .AddDirectoryTarget("disk", sp => Path.Combine(ResolveDataRoot(sp), "final")));

        var app = builder.Build();
        var httpsSettings = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<HttpsSettings>>()
            .Value;

        ConfigureMiddlewarePipeline(
            app,
            forwardedHeadersSettings,
            httpsSettings,
            corsSettings,
            rateLimiterSettings);

        MapEndpoints(app);

        app.Run();
    }

    private static void ConfigureJsonAndProblemDetails(WebApplicationBuilder builder)
    {
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.SerializerOptions.PropertyNameCaseInsensitive = true;
            options.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
            options.SerializerOptions.MaxDepth = 16;
        });

        builder.Services.AddProblemDetails(options =>
        {
            options.CustomizeProblemDetails = context =>
            {
                var currentTraceId = Activity.Current?.Id ?? context.HttpContext.TraceIdentifier;
                if (!string.IsNullOrWhiteSpace(currentTraceId))
                {
                    context.ProblemDetails.Extensions["traceId"] = currentTraceId;
                }

                if (context.HttpContext.Items.TryGetValue(UploadApiSecurityConstants.CorrelationIdItemKey, out var corr)
                    && corr is string currentCorrelationId
                    && !string.IsNullOrWhiteSpace(currentCorrelationId))
                {
                    context.ProblemDetails.Extensions["correlationId"] = currentCorrelationId;
                }
            };
        });
    }

    private static void ConfigureRequestTimeouts(
        WebApplicationBuilder builder,
        RequestTimeoutsSettings settings)
    {
        var defaultSeconds = Math.Clamp(settings.DefaultSeconds, 5, 120);
        var uploadSeconds = Math.Clamp(settings.UploadSeconds, 30, 1800);

        builder.Services.AddRequestTimeouts(options =>
        {
            options.DefaultPolicy = new RequestTimeoutPolicy
            {
                Timeout = TimeSpan.FromSeconds(defaultSeconds),
                TimeoutStatusCode = StatusCodes.Status504GatewayTimeout,
            };
            options.AddPolicy(
                UploadApiSecurityConstants.UploadTimeoutPolicy,
                new RequestTimeoutPolicy
                {
                    Timeout = TimeSpan.FromSeconds(uploadSeconds),
                    TimeoutStatusCode = StatusCodes.Status504GatewayTimeout,
                });
        });
    }

    private static void ConfigureAuthenticationAndAuthorization(WebApplicationBuilder builder)
    {
        builder.Services.AddAuthentication(UploadApiSecurityConstants.AuthenticationScheme)
            .AddCookie(UploadApiSecurityConstants.AuthenticationScheme);

        builder.Services
            .AddOptions<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>(
                UploadApiSecurityConstants.AuthenticationScheme)
            .Configure<Microsoft.Extensions.Options.IOptions<HttpsSettings>>((
                options,
                httpsOptions) =>
            {
                var https = httpsOptions.Value;
                var requireHttpsCookie = https.EnableHsts || https.EnableHttpsRedirection;

                // Use the OWASP __Host- cookie prefix whenever HTTPS is enforced.
                options.Cookie.Name = requireHttpsCookie ? "__Host-Adasko.UploadDemo" : "Adasko.UploadDemo";
                options.Cookie.Path = "/";
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.HttpOnly = true;
                options.Cookie.IsEssential = true;
                options.Cookie.SecurePolicy = requireHttpsCookie
                    ? CookieSecurePolicy.Always
                    : CookieSecurePolicy.SameAsRequest;
                options.ExpireTimeSpan = TimeSpan.FromHours(1);
                options.SlidingExpiration = false;
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            });

        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(
                UploadApiSecurityConstants.UploadAuthorizationPolicy,
                policy => policy.RequireAuthenticatedUser());
    }

    private static void ConfigureMiddlewarePipeline(
        WebApplication app,
        ForwardedHeadersSettings forwardedHeadersSettings,
        HttpsSettings httpsSettings,
        CorsSettings corsSettings,
        RateLimiterSettings rateLimiterSettings)
    {
        if (forwardedHeadersSettings.Enabled)
        {
            app.UseForwardedHeaders();
        }

        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseExceptionHandler();
        app.UseStatusCodePages();

        if (httpsSettings.EnableHsts)
        {
            app.UseHsts();
        }

        if (httpsSettings.EnableHttpsRedirection)
        {
            app.UseHttpsRedirection();
        }

        app.UseSecurityHeaders(SecurityHeadersExtensions.BuildApiSecurityHeaderPolicy(httpsSettings));
        app.UseMiddleware<ApiNoCacheMiddleware>();
        app.UseRequestTimeouts();
        app.UseRouting();

        if (corsSettings.Enabled)
        {
            app.UseCors(UploadApiSecurityConstants.CorsPolicyName);
        }

        app.UseAuthentication();

        if (rateLimiterSettings.Enabled)
        {
            app.UseRateLimiter();
        }

        app.UseAuthorization();
    }

    private static string ResolveDataRoot(IServiceProvider services)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var environment = services.GetRequiredService<IHostEnvironment>();
        return Path.GetFullPath(
            configuration["Uploads:DataRoot"] ?? "sample-data",
            environment.ContentRootPath);
    }

    private static void MapEndpoints(WebApplication app)
    {
        var hybridSyncThresholdBytes = app.Configuration.GetValue(
            "Uploads:HybridSyncThresholdBytes",
            10L * 1024 * 1024);
        app.MapUploadApiHealthProbes();

        app.MapPost(
            "/demo/session",
            async Task<IResult> (HttpContext context) =>
            {
                // This is local demo authentication, not an identity provider. No CORS policy permits other sites to send this header.
                if (context.Request.Headers["X-Upload-Demo"] is not { Count: 1 } value || value[0] != "1")
                {
                    return Results.BadRequest();
                }

                if (context.Request.ContentLength is > 0)
                {
                    return Results.BadRequest();
                }

                if (context.User.Identity?.IsAuthenticated != true)
                {
                    var identity = new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString("D"))],
                        UploadApiSecurityConstants.AuthenticationScheme);
                    await context.SignInAsync(
                        UploadApiSecurityConstants.AuthenticationScheme,
                        new ClaimsPrincipal(identity)).ConfigureAwait(false);
                }

                return Results.NoContent();
            }).RequireRateLimiting(UploadApiSecurityConstants.SessionRateLimitPolicy);

        var limits = new UploadLimits
        {
            MaxFileBytes = MaximumFileBytes,
            MaxBatchBytes = 64L * 1024 * 1024
        };

        app.MapUploadProgress("/hubs/uploads")
            .DisableRequestTimeout();

        app.MapValidatedUpload(
                "/uploads/form",
                new UploadEndpointOptions
                {
                    SourceName = "form",
                    PipelineName = PipelineName,
                    TargetName = "disk",
                    AuthorizationPolicy = UploadApiSecurityConstants.UploadAuthorizationPolicy,
                    Limits = limits,
                })
            .RequireRateLimiting(UploadApiSecurityConstants.UploadRateLimitPolicy)
            .WithRequestTimeout(UploadApiSecurityConstants.UploadTimeoutPolicy);

        app.MapValidatedUpload(
                "/uploads/stream",
                new UploadEndpointOptions
                {
                    SourceName = "stream",
                    PipelineName = PipelineName,
                    TargetName = "disk",
                    AuthorizationPolicy = UploadApiSecurityConstants.UploadAuthorizationPolicy,
                    Limits = limits,
                })
            .RequireRateLimiting(UploadApiSecurityConstants.UploadRateLimitPolicy)
            .WithRequestTimeout(UploadApiSecurityConstants.UploadTimeoutPolicy);

        var asyncOptions = new AsyncUploadEndpointOptions
        {
            SourceName = "stream",
            PipelineName = PipelineName,
            QuarantineTargetName = "quarantine",
            DestinationTargetName = "disk",
            AuthorizationPolicy = UploadApiSecurityConstants.UploadAuthorizationPolicy,
            Limits = limits,
            Mode = UploadJobMode.DeferredWorker,
            StatusUrlTemplate = "/uploads/status/{jobId}",
            HybridSyncThresholdBytes = hybridSyncThresholdBytes,
        };

        app.MapAsyncValidatedUpload("/uploads/async", asyncOptions)
            .RequireRateLimiting(UploadApiSecurityConstants.UploadRateLimitPolicy)
            .WithRequestTimeout(UploadApiSecurityConstants.UploadTimeoutPolicy);

        app.MapHybridValidatedUpload("/uploads/hybrid", asyncOptions)
            .RequireRateLimiting(UploadApiSecurityConstants.UploadRateLimitPolicy)
            .WithRequestTimeout(UploadApiSecurityConstants.UploadTimeoutPolicy);

        app.MapUploadStatus("/uploads/status/{jobId}", UploadApiSecurityConstants.UploadAuthorizationPolicy);

        app.MapUploadCancel("/uploads/{jobId}/cancel", UploadApiSecurityConstants.UploadAuthorizationPolicy);
    }
}
