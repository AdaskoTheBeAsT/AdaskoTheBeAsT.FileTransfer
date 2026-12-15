using System.Security.Claims;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

/// <summary>
/// ASP.NET Core DI and Minimal API endpoint extensions for asynchronous uploads (Mode 2A/2B),
/// hybrid size-threshold routing, status/cancel management, and Mode 3 direct-to-cloud negotiation.
/// </summary>
public static class AsyncUploadEndpoints
{
    public const string ExecutionModeHeaderName = "X-Upload-Execution-Mode";

    /// <summary>
    /// Registers the default async upload abstractions (<see cref="IUploadJobStore"/> and segregated sub-interfaces,
    /// pluggable <see cref="IUploadPromotionStrategy"/> + <see cref="IUploadPromotionService"/>,
    /// <see cref="IAsyncUploadQueue"/>, <see cref="IUploadJobDispatcherSelector"/>, <see cref="IUploadExecutionScopeFactory"/>,
    /// <see cref="IQuarantineCleanupService"/>, <see cref="IUploadJobEventNotifier"/>,
    /// <see cref="IAsyncUploadExecutor"/>, <see cref="IDirectUploadExecutor"/>, <see cref="IUploadJobProcessor"/>,
    /// <see cref="UploadProcessingWorker"/>, and <see cref="QuarantineReaperHostedService"/>).
    /// </summary>
    public static IServiceCollection AddAsyncUploadProcessing(
        this IServiceCollection services,
        Action<AsyncUploadProcessingOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new AsyncUploadProcessingOptions();
        configure?.Invoke(options);

        services.AddUploadEndpoints();
        services.TryAddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);

        services.TryAddSingleton<IUploadJobStore, InMemoryUploadJobStore>();
        services.TryAddSingleton<IUploadJobReader>(sp => sp.GetRequiredService<IUploadJobStore>());
        services.TryAddSingleton<IUploadJobWriter>(sp => sp.GetRequiredService<IUploadJobStore>());
        services.TryAddSingleton<IUploadJobQueryStore>(sp => sp.GetRequiredService<IUploadJobStore>());

        services.TryAddSingleton<IUploadEventPublisher>(NullUploadEventPublisher.Instance);
        services.TryAddSingleton<IQuarantineCleanupService>(sp =>
        {
            var logger = sp.GetService<ILogger<DefaultQuarantineCleanupService>>();
            return new DefaultQuarantineCleanupService(
                logger is null
                    ? null
                    : (
                        ex,
                        file) => logger.LogWarning(
                        ex,
                        "Best-effort quarantine cleanup failed for object '{ObjectId}'.",
                        file.QuarantineReceipt.Id));
        });
        services.TryAddSingleton<IUploadJobEventNotifier>(sp =>
        {
            var logger = sp.GetService<ILogger<DefaultUploadJobEventNotifier>>();
            return new DefaultUploadJobEventNotifier(
                sp.GetService<IUploadEventPublisher>(),
                sp.GetService<TimeProvider>(),
                logger is null
                    ? null
                    : (
                        ex,
                        job,
                        eventType) => logger.LogWarning(
                        ex,
                        "Failed to publish domain event {EventType} for upload job {JobId}.",
                        eventType,
                        job.JobId));
        });

        services.TryAddEnumerable(
        [
            ServiceDescriptor.Singleton<IUploadPromotionStrategy, TagInPlacePromotionStrategy>(),
            ServiceDescriptor.Singleton<IUploadPromotionStrategy, ServerSideCopyPromotionStrategy>(),
            ServiceDescriptor.Singleton<IUploadPromotionStrategy, StreamingFallbackPromotionStrategy>(),
        ]);
        services.TryAddSingleton<IUploadPromotionService>(sp => new DefaultUploadPromotionService(
            sp.GetServices<IUploadPromotionStrategy>(),
            sp.GetRequiredService<IQuarantineCleanupService>()));

        services.TryAddSingleton<IUploadExecutionScopeFactory, DefaultUploadExecutionScopeFactory>();

        services.TryAddSingleton<IAsyncUploadQueue>(_ => new ChannelAsyncUploadQueue(options.QueueCapacity));
        services.TryAddSingleton<IAsyncUploadQueueWriter>(sp => sp.GetRequiredService<IAsyncUploadQueue>());
        services.TryAddSingleton<IAsyncUploadQueueReader>(sp => sp.GetRequiredService<IAsyncUploadQueue>());

        services.TryAddEnumerable(
        [
            ServiceDescriptor.Singleton<IUploadJobDispatcher, LocalQueueUploadJobDispatcher>(),
            ServiceDescriptor.Singleton<IUploadJobDispatcher, ExternalAsyncScanDispatcherAdapter>(),
        ]);
        services.TryAddSingleton<IUploadJobDispatcherSelector, DefaultUploadJobDispatcherSelector>();

        services.TryAddSingleton<IUploadJobRuntimeServices, DefaultUploadJobRuntimeServices>();
        services.TryAddSingleton<IUploadJobCancellationRegistry, UploadJobCancellationRegistry>();
        services.TryAddSingleton<IUploadJobProcessor, DefaultUploadJobProcessor>();
        services.TryAddSingleton<IAsyncUploadExecutor, DefaultAsyncUploadExecutor>();
        services.TryAddSingleton<IDirectUploadExecutor, DefaultDirectUploadExecutor>();

        services.TryAddSingleton<UploadProcessingWorker>();
        services.TryAddSingleton<QuarantineReaperHostedService>();
        services.TryAddSingleton<IQuarantineReaper>(sp => sp.GetRequiredService<QuarantineReaperHostedService>());
        services.AddHostedService(sp => sp.GetRequiredService<UploadProcessingWorker>());
        services.AddHostedService(sp => sp.GetRequiredService<QuarantineReaperHostedService>());
        return services;
    }

    /// <summary>Fluent builder overload calling <see cref="AddAsyncUploadProcessing(IServiceCollection, Action{AsyncUploadProcessingOptions}?)"/>.</summary>
    public static IFileTransferBuilder AddAsyncUploadProcessing(
        this IFileTransferBuilder builder,
        Action<AsyncUploadProcessingOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddAsyncUploadProcessing(configure);
        return builder;
    }

    /// <summary>Maps an asynchronous validated upload endpoint returning <c>202 Accepted</c>.</summary>
    public static RouteHandlerBuilder MapAsyncValidatedUpload(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        Action<AsyncUploadEndpointOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new AsyncUploadEndpointOptions();
        configure(options);
        return endpoints.MapAsyncValidatedUpload(pattern, options);
    }

    /// <summary>Maps an asynchronous validated upload endpoint returning <c>202 Accepted</c>.</summary>
    public static RouteHandlerBuilder MapAsyncValidatedUpload(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        AsyncUploadEndpointOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        ValidateAsyncRegistrations(endpoints.ServiceProvider, options);

        return endpoints.MapPost(
                pattern,
                (
                    HttpContext context,
                    IAsyncUploadExecutor executor) => executor.ExecuteAsync(context, options, context.RequestAborted))
            .RequireAuthorization(options.AuthorizationPolicy)
            .RequireAuthorization();
    }

    /// <summary>Maps a hybrid size-threshold upload endpoint routing between synchronous Mode 1 and asynchronous Mode 2A/2B.</summary>
    public static RouteHandlerBuilder MapHybridValidatedUpload(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        Action<AsyncUploadEndpointOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new AsyncUploadEndpointOptions();
        configure(options);
        return endpoints.MapHybridValidatedUpload(pattern, options);
    }

    /// <summary>Maps a hybrid size-threshold upload endpoint.</summary>
    public static RouteHandlerBuilder MapHybridValidatedUpload(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        AsyncUploadEndpointOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        ValidateAsyncRegistrations(endpoints.ServiceProvider, options);

        var syncExecution = new UploadExecutionOptions
        {
            SourceName = options.SourceName,
            TargetName = options.DestinationTargetName,
            PipelineName = options.PipelineName,
            Limits = options.Limits,
        };

        return endpoints.MapPost(
                pattern,
                async (
                    HttpContext context,
                    IHttpUploadExecutor syncExecutor,
                    IAsyncUploadExecutor asyncExecutor,
                    IUploadProgressNotifier progressNotifier) =>
                {
                    var contentLength = context.Request.ContentLength;
                    if (contentLength.HasValue && contentLength.Value <= options.HybridSyncThresholdBytes)
                    {
                        if (context.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 } userId)
                        {
                            return Results.Forbid();
                        }

                        if (!UploadJobHttpMapper.TryParseUploadId(context, out var uploadId))
                        {
                            return Results.BadRequest(new { error = "InvalidUploadId" });
                        }

                        context.Response.Headers[ExecutionModeHeaderName] = "Sync";
                        try
                        {
                            var result = await syncExecutor.ExecuteAsync(
                                context,
                                syncExecution,
                                progressNotifier.ForUser(userId, uploadId),
                                context.RequestAborted).ConfigureAwait(false);
                            return Results.Ok(result);
                        }
                        catch (UploadRejectedException error)
                        {
                            return UploadEndpoints.ToResult(error);
                        }
                        catch (BadHttpRequestException error)
                        {
                            return Results.StatusCode(error.StatusCode);
                        }
                    }

                    context.Response.Headers[ExecutionModeHeaderName] = "Async";
                    return await asyncExecutor.ExecuteAsync(context, options, context.RequestAborted)
                        .ConfigureAwait(false);
                })
            .RequireAuthorization(options.AuthorizationPolicy)
            .RequireAuthorization();
    }

    /// <summary>Maps an authenticated <c>GET</c> status polling endpoint for asynchronous upload jobs with strict owner IDOR checks.</summary>
    public static RouteHandlerBuilder MapUploadStatus(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        string authorizationPolicy,
        string routeParameterName = "jobId")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentException.ThrowIfNullOrWhiteSpace(authorizationPolicy);
        ArgumentException.ThrowIfNullOrWhiteSpace(routeParameterName);

        return endpoints.MapGet(
                pattern,
                (
                    HttpContext context,
                    IAsyncUploadExecutor executor) => executor.GetStatusAsync(
                    context,
                    routeParameterName,
                    context.RequestAborted))
            .RequireAuthorization(authorizationPolicy)
            .RequireAuthorization();
    }

    /// <summary>Maps an authenticated cancellation endpoint (<c>DELETE</c> and <c>POST</c>) for non-terminal asynchronous upload jobs.</summary>
    public static RouteHandlerBuilder MapUploadCancel(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        string authorizationPolicy,
        string routeParameterName = "jobId")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentException.ThrowIfNullOrWhiteSpace(authorizationPolicy);
        ArgumentException.ThrowIfNullOrWhiteSpace(routeParameterName);

        return endpoints.MapMethods(
                pattern,
                [HttpMethods.Delete, HttpMethods.Post],
                (
                    HttpContext context,
                    IAsyncUploadExecutor executor) => executor.CancelAsync(
                    context,
                    routeParameterName,
                    context.RequestAborted))
            .RequireAuthorization(authorizationPolicy)
            .RequireAuthorization();
    }

    /// <summary>Maps a Mode 3 direct-to-cloud presigned upload negotiation endpoint.</summary>
    public static RouteHandlerBuilder MapDirectUploadNegotiation(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        Action<DirectUploadNegotiationOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new DirectUploadNegotiationOptions();
        configure(options);
        return endpoints.MapDirectUploadNegotiation(pattern, options);
    }

    /// <summary>Maps a Mode 3 direct-to-cloud presigned upload negotiation endpoint.</summary>
    public static RouteHandlerBuilder MapDirectUploadNegotiation(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        DirectUploadNegotiationOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        return endpoints.MapPost(
                pattern,
                (
                    HttpContext context,
                    DirectUploadNegotiateRequest request,
                    IDirectUploadExecutor executor) => executor.NegotiateAsync(
                    context,
                    options,
                    request,
                    context.RequestAborted))
            .RequireAuthorization(options.AuthorizationPolicy)
            .RequireAuthorization();
    }

    /// <summary>Maps an authenticated <c>POST</c> completion endpoint for Mode 3 direct-to-cloud uploads.</summary>
    public static RouteHandlerBuilder MapDirectUploadComplete(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        string authorizationPolicy,
        string routeParameterName = "jobId")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentException.ThrowIfNullOrWhiteSpace(authorizationPolicy);
        ArgumentException.ThrowIfNullOrWhiteSpace(routeParameterName);

        return endpoints.MapPost(
                pattern,
                (
                    HttpContext context,
                    DirectUploadCompleteRequest? request,
                    IDirectUploadExecutor executor) => executor.CompleteAsync(
                    context,
                    routeParameterName,
                    request,
                    context.RequestAborted))
            .RequireAuthorization(authorizationPolicy)
            .RequireAuthorization();
    }

    private static void ValidateAsyncRegistrations(
        IServiceProvider serviceProvider,
        AsyncUploadEndpointOptions options)
    {
        if (serviceProvider.GetService<IServiceProviderIsService>() is { } services
            && (!services.IsService(typeof(IUploadJobStore)) || !services.IsService(typeof(IAsyncUploadExecutor))))
        {
            throw new InvalidOperationException(
                "Async upload services are not registered. Call AddAsyncUploadProcessing().");
        }

        if (serviceProvider.GetService<IServiceProviderIsKeyedService>() is { } keyedServices)
        {
            RequireNamed<IHttpUploadSource>(keyedServices, options.SourceName, "upload source");
            RequireNamed<UploadPipeline>(keyedServices, options.PipelineName, "upload pipeline");
            RequireNamed<IUploadStorage>(keyedServices, options.QuarantineTargetName, "quarantine upload target");
            RequireNamed<IUploadStorage>(keyedServices, options.DestinationTargetName, "destination upload target");
        }

        serviceProvider.GetService<IFileTransferRegistry>()?.ValidatePipeline(options.PipelineName);
    }

    private static void RequireNamed<T>(
        IServiceProviderIsKeyedService services,
        string name,
        string label)
    {
        if (!services.IsKeyedService(typeof(T), name))
        {
            throw new InvalidOperationException($"No {label} ({typeof(T).Name}) is registered with the name '{name}'.");
        }
    }
}
