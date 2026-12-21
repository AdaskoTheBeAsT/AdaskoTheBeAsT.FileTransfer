using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using AdaskoTheBeAsT.FileScan.Engine.ClamAV;
using AdaskoTheBeAsT.FileScan.Engine.Composite;
using AdaskoTheBeAsT.FileScan.Engine.YaraX.Remote;
using AdaskoTheBeAsT.FileTransfer;
using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileTransfer.Detector.FileSignatures;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes;
using AdaskoTheBeAsT.FileTransfer.Notification.SignalR;
using AdaskoTheBeAsT.FileTransfer.Notification.Sse;
using AdaskoTheBeAsT.FileTransfer.Scanner.FileScan;
using AdaskoTheBeAsT.FileTransfer.Source.Multipart;
using Microsoft.AspNetCore.Http.Timeouts;
using UploadApi.Extensions;
using UploadApi.Middleware;
using UploadApi.Options;
using UploadApi.Security;

namespace UploadApi;

public class Program
{
    private const string PipelineName = "demo";
    private const long DefaultMaximumFileBytes = 64L * 1024 * 1024;
    private const long DefaultMaximumBatchBytes = 128L * 1024 * 1024;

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
        var maxFileBytes = ResolveMaxFileBytes(builder.Configuration);

        var entraSettings = builder.AddUploadApiAuthenticationAndAuthorization();

        if (string.IsNullOrWhiteSpace(fileScanUrl))
        {
            builder.Services.AddFileScanClamAvEngine(clam =>
            {
                clam.Host = clamHost;
                clam.Port = clamPort;
                clam.MaximumFileBytes = maxFileBytes;
            });
            builder.Services.AddFileScanYaraXRemoteHttpEngine(
                yara => yara.Url = yaraXUrl,
                engine => engine.MaximumFileBytes = maxFileBytes);
            builder.Services.AddFileScanCompositeEngine();
        }

        builder.Services.AddHealthChecks()
            .AddCheck<StorageDirectoriesHealthCheck>("storage_workspace", tags: ["ready"]);

        builder.Services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddAsyncUploadProcessing()
            .AddSignalRUploadNotifications()
            .AddSseUploadNotifications()
            .AddStaging(
                "shared",
                sp => new UploadStagingOptions
                {
                    Directory = ResolveStoragePaths(sp).StagingDirectory,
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
                        .AddLibmagicMimeDetector()
                        .AddFileSignaturesMimeDetector()
                        .AddManagedCodeMimeTypesMimeDetector()
                        .UseMimeDetectionStrategy(UploadMimeDetectionStrategy.Consensus)
                        .UseParallelMimeDetectors();

                    if (!string.IsNullOrWhiteSpace(fileScanUrl))
                    {
                        p.UseFileScanScanner(
                            new FileScanUploadScannerOptions
                            {
                                Url = fileScanUrl,
                                MaximumFileBytes = maxFileBytes,
                            });
                    }
                    else
                    {
                        var engineScannerOptions = new FileScanEngineUploadScannerOptions
                        {
                            MaximumFileBytes = maxFileBytes,
                        };
                        p.AddFileScanEngine<ClamAvScanEngine>(engineScannerOptions)
                            .AddFileScanEngine<YaraXRemoteScanEngine>(engineScannerOptions)
                            .UseParallelScanners();
                    }
                })
            .AddDirectoryTarget("quarantine", sp => ResolveStoragePaths(sp).QuarantineDirectory)
            .AddDirectoryTarget("disk", sp => ResolveStoragePaths(sp).FinalDirectory));

        var app = builder.Build();
        var httpsSettings = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<HttpsSettings>>()
            .Value;

        ConfigureMiddlewarePipeline(
            app,
            forwardedHeadersSettings,
            httpsSettings,
            corsSettings,
            rateLimiterSettings);

        MapEndpoints(app, entraSettings);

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

    private static long ResolveMaxFileBytes(IConfiguration configuration) =>
        Math.Clamp(
            configuration.GetValue("Uploads:MaxFileBytes", DefaultMaximumFileBytes),
            1024L,
            UploadLimits.MaximumFileBytes);

    private static long ResolveMaxBatchBytes(
        IConfiguration configuration,
        long maxFileBytes) =>
        Math.Clamp(
            configuration.GetValue("Uploads:MaxBatchBytes", DefaultMaximumBatchBytes),
            maxFileBytes,
            long.MaxValue - (1024L * 1024L));

    private static UploadsStoragePaths ResolveStoragePaths(IServiceProvider services)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var environment = services.GetRequiredService<IHostEnvironment>();
        return UploadsStorageExtensions.ResolveUploadsStoragePaths(configuration, environment);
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

    private static void MapEndpoints(
        WebApplication app,
        EntraSettings entraSettings)
    {
        var hybridSyncThresholdBytes = app.Configuration.GetValue(
            "Uploads:HybridSyncThresholdBytes",
            10L * 1024 * 1024);
        app.MapUploadApiHealthProbes();
        app.MapUploadApiAuthEndpoints(entraSettings);

        var maxFileBytes = ResolveMaxFileBytes(app.Configuration);
        var maxBatchBytes = ResolveMaxBatchBytes(app.Configuration, maxFileBytes);
        var limits = new UploadLimits
        {
            MaxFileBytes = maxFileBytes,
            MaxBatchBytes = maxBatchBytes,
        };

        app.MapSignalRUploadNotifications("/hubs/uploads")
            .DisableRequestTimeout();

        app.MapSseUploadNotifications("/events/uploads", UploadApiSecurityConstants.UploadAuthorizationPolicy)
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
