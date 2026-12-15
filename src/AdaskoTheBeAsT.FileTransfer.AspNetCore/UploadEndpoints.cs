using System.Globalization;
using System.Security.Claims;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

public static class UploadEndpoints
{
    private static readonly string[] DownloadHttpMethods = [HttpMethods.Get, HttpMethods.Head];

    /// <summary>Registers the shared HTTP upload/download executors and SignalR progress services.</summary>
    public static IServiceCollection AddUploadEndpoints(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddLogging();
        services.AddSignalR();
        services.TryAddSingleton<SignalRUploadProgress>();
        services.TryAddSingleton<IUploadProgressNotifier>(sp => sp.GetRequiredService<SignalRUploadProgress>());
        services.TryAddSingleton<IHttpUploadExecutor, HttpUploadExecutor>();
        services.TryAddSingleton<IHttpDownloadExecutor, HttpDownloadExecutor>();
        return services;
    }

    /// <summary>Maps the authenticated SignalR progress hub.</summary>
    public static HubEndpointConventionBuilder MapUploadProgress(
        this IEndpointRouteBuilder endpoints,
        string pattern)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        return endpoints.MapHub<UploadProgressHub>(pattern, options => options.CloseOnAuthenticationExpiration = true);
    }

    /// <summary>Maps an upload endpoint wiring one named source, one named pipeline, and one named storage target.</summary>
    public static RouteHandlerBuilder MapValidatedUpload(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        Action<UploadEndpointOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new UploadEndpointOptions();
        configure(options);
        return endpoints.MapValidatedUpload(pattern, options);
    }

    /// <summary>Maps an upload endpoint wiring one named source, one named pipeline, and one named storage target.</summary>
    public static RouteHandlerBuilder MapValidatedUpload(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        UploadEndpointOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.SourceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.TargetName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.PipelineName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.AuthorizationPolicy);
        options.Limits?.Validate();

        ValidateEndpointRegistrations(endpoints.ServiceProvider, options);

        var executionOptions = new UploadExecutionOptions
        {
            SourceName = options.SourceName,
            TargetName = options.TargetName,
            PipelineName = options.PipelineName,
            Limits = options.Limits,
        };

        return endpoints.MapPost(
            pattern,
            async (
                HttpContext context,
                IHttpUploadExecutor executor,
                IUploadProgressNotifier signalR) =>
            {
                if (context.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 } userId)
                {
                    return Results.Forbid();
                }

                if (context.Request.Headers["X-Upload-Id"] is not { Count: 1 } ids
                    || !Guid.TryParseExact(ids[0], "D", out var id) || id == Guid.Empty)
                {
                    return Results.BadRequest(new { error = "InvalidUploadId" });
                }

                try
                {
                    var result = await executor.ExecuteAsync(
                        context,
                        executionOptions,
                        signalR.ForUser(userId, id),
                        context.RequestAborted).ConfigureAwait(false);
                    return Results.Ok(result);
                }
                catch (UploadRejectedException error)
                {
                    return ToResult(error);
                }
                catch (BadHttpRequestException error)
                {
                    return Results.StatusCode(error.StatusCode);
                }
            }).RequireAuthorization(options.AuthorizationPolicy).RequireAuthorization();
    }

    /// <summary>Maps an authenticated streaming download endpoint (GET and HEAD) for a named storage target.</summary>
    public static RouteHandlerBuilder MapFileDownload(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        Action<DownloadEndpointOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new DownloadEndpointOptions();
        configure(options);
        return endpoints.MapFileDownload(pattern, options);
    }

    /// <summary>Maps an authenticated streaming download endpoint (GET and HEAD) for a named storage target.</summary>
    public static RouteHandlerBuilder MapFileDownload(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        DownloadEndpointOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.TargetName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.AuthorizationPolicy);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.RouteIdParameter);

        ValidateDownloadEndpointRegistrations(endpoints.ServiceProvider, options);

        var snapshot = new DownloadRouteConfig(
            options.RouteIdParameter,
            options.TargetName,
            options.CacheControl,
            options.EnableRangeProcessing,
            options.ResolveFileAsync);

        return endpoints.MapMethods(
                pattern,
                DownloadHttpMethods,
                (
                    HttpContext context,
                    IHttpDownloadExecutor executor) => HandleFileDownloadAsync(context, executor, snapshot))
            .RequireAuthorization(options.AuthorizationPolicy)
            .RequireAuthorization();
    }

    private static async Task<IResult> HandleFileDownloadAsync(
        HttpContext context,
        IHttpDownloadExecutor executor,
        DownloadRouteConfig config)
    {
        if (context.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 })
        {
            return Results.Forbid();
        }

        var rawId = context.Request.RouteValues[config.RouteParam]?.ToString();
        if (string.IsNullOrWhiteSpace(rawId))
        {
            return Results.Json(
                new { error = nameof(DownloadError.InvalidRequest) },
                statusCode: StatusCodes.Status400BadRequest);
        }

        var (execution, errorResult) = await ResolveDownloadExecutionAsync(context, rawId, config)
            .ConfigureAwait(false);
        if (errorResult is not null)
        {
            return errorResult;
        }

        try
        {
            await executor.ExecuteAsync(context, execution!, progress: null, context.RequestAborted)
                .ConfigureAwait(false);
            return Results.Empty;
        }
        catch (DownloadFailedException error) when (!context.Response.HasStarted)
        {
            return ToResult(error, context.Response);
        }
    }

    private static async Task<(DownloadExecutionOptions? Execution, IResult? ErrorResult)>
        ResolveDownloadExecutionAsync(
            HttpContext context,
            string rawId,
            DownloadRouteConfig config)
    {
        if (config.ResolveFileAsync is null)
        {
            return (
                new DownloadExecutionOptions
                {
                    TargetName = config.DefaultTargetName,
                    Id = rawId,
                    CacheControl = config.DefaultCacheControl,
                    EnableRangeProcessing = config.EnableRange,
                },
                null);
        }

        var resolution = await config.ResolveFileAsync(context, rawId, context.RequestAborted).ConfigureAwait(false);
        if (resolution is null || resolution.Kind == DownloadResolutionKind.NotFound)
        {
            return (
                null,
                Results.Json(
                    new { error = nameof(DownloadError.NotFound) },
                    statusCode: StatusCodes.Status404NotFound));
        }

        if (resolution.Kind == DownloadResolutionKind.Forbid)
        {
            return (null, Results.Forbid());
        }

        return (
            new DownloadExecutionOptions
            {
                TargetName = string.IsNullOrWhiteSpace(resolution.TargetName)
                    ? config.DefaultTargetName
                    : resolution.TargetName,
                Id = resolution.Id!,
                FileName = resolution.FileName,
                ContentType = resolution.ContentType,
                Inline = resolution.Inline,
                CacheControl = resolution.CacheControl ?? config.DefaultCacheControl,
                EnableRangeProcessing = config.EnableRange,
                IfMatch = resolution.IfMatch,
            },
            null);
    }

    private sealed record DownloadRouteConfig(
        string RouteParam,
        string DefaultTargetName,
        string? DefaultCacheControl,
        bool EnableRange,
        Func<HttpContext, string, CancellationToken, ValueTask<DownloadResolution>>? ResolveFileAsync);

    /// <summary>Converts an <see cref="UploadRejectedException"/> into the standard HTTP error response.</summary>
    public static IResult ToResult(UploadRejectedException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return Results.Json(new { error = error.Error.ToString() }, statusCode: StatusCode(error.Error));
    }

    /// <summary>Converts a <see cref="DownloadFailedException"/> into the standard HTTP error response.</summary>
    public static IResult ToResult(DownloadFailedException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return Results.Json(new { error = error.Error.ToString() }, statusCode: StatusCode(error.Error));
    }

    private static IResult ToResult(
        DownloadFailedException error,
        HttpResponse response)
    {
        if (error.Error == DownloadError.RangeNotSatisfiable && error.TotalLength.HasValue)
        {
            response.Headers.ContentRange = string.Create(
                CultureInfo.InvariantCulture,
                $"bytes */{error.TotalLength.Value}");
        }

        return ToResult(error);
    }

    private static void ValidateEndpointRegistrations(
        IServiceProvider serviceProvider,
        UploadEndpointOptions options)
    {
        if (serviceProvider.GetService<IServiceProviderIsService>() is { } services
            && (!services.IsService(typeof(IUploadProgressNotifier))
                || !services.IsService(typeof(IHttpUploadExecutor))))
        {
            throw new InvalidOperationException(
                "ASP.NET Core upload endpoint services are not registered. Call AddAspNetCoreEndpoints() or AddUploadEndpoints().");
        }

        if (serviceProvider.GetService<IServiceProviderIsKeyedService>() is { } keyedServices)
        {
            RequireNamedService<IHttpUploadSource>(keyedServices, options.SourceName, "upload source");
            RequireNamedService<UploadPipeline>(keyedServices, options.PipelineName, "upload pipeline");
            RequireNamedService<IUploadStorage>(keyedServices, options.TargetName, "upload target");
        }

        serviceProvider.GetService<IFileTransferRegistry>()?.ValidatePipeline(options.PipelineName);
    }

    private static void ValidateDownloadEndpointRegistrations(
        IServiceProvider serviceProvider,
        DownloadEndpointOptions options)
    {
        if (serviceProvider.GetService<IServiceProviderIsService>() is { } services
            && !services.IsService(typeof(IHttpDownloadExecutor)))
        {
            throw new InvalidOperationException(
                "ASP.NET Core download endpoint services are not registered. Call AddAspNetCoreEndpoints() or AddUploadEndpoints().");
        }

        if (serviceProvider.GetService<IServiceProviderIsKeyedService>() is { } keyedServices
            && !keyedServices.IsKeyedService(typeof(IDownloadStorage), options.TargetName))
        {
            throw new InvalidOperationException(
                $"No download target ({nameof(IDownloadStorage)}) is registered with the name '{options.TargetName}'.");
        }
    }

    private static void RequireNamedService<T>(
        IServiceProviderIsKeyedService services,
        string name,
        string label)
    {
        if (!services.IsKeyedService(typeof(T), name))
        {
            throw new InvalidOperationException($"No {label} ({typeof(T).Name}) is registered with the name '{name}'.");
        }
    }

    private static int StatusCode(UploadError error) => error switch
    {
        UploadError.UnsupportedMediaType or UploadError.MimeNotAllowed => StatusCodes.Status415UnsupportedMediaType,
        UploadError.TooLarge => StatusCodes.Status413PayloadTooLarge,
        UploadError.Malware or UploadError.ScanIncomplete => StatusCodes.Status422UnprocessableEntity,
        UploadError.ScannerUnavailable or UploadError.Busy => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status400BadRequest,
    };

    private static int StatusCode(DownloadError error) => error switch
    {
        DownloadError.NotFound => StatusCodes.Status404NotFound,
        DownloadError.PreconditionFailed => StatusCodes.Status412PreconditionFailed,
        DownloadError.RangeNotSatisfiable => StatusCodes.Status416RangeNotSatisfiable,
        DownloadError.UnsupportedRange => StatusCodes.Status501NotImplemented,
        DownloadError.Unavailable => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status400BadRequest,
    };
}
