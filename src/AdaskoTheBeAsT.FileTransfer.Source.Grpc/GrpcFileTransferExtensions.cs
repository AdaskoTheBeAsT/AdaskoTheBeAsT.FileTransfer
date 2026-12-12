using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AdaskoTheBeAsT.FileTransfer.Source.Grpc;

public static class GrpcFileTransferExtensions
{
    /// <summary>Registers <see cref="IGrpcUploadExecutor"/> and <see cref="IGrpcDownloadExecutor"/> so custom or built-in gRPC services can stream uploads and downloads.</summary>
    public static IFileTransferBuilder AddGrpcUploads(this IFileTransferBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddScoped<IGrpcUploadExecutor, GrpcUploadExecutor>();
        builder.Services.TryAddScoped<IGrpcDownloadExecutor, GrpcDownloadExecutor>();
        return builder;
    }

    /// <summary>Registers gRPC server services, <see cref="IGrpcUploadExecutor"/>, and configuration for the turnkey <see cref="FileTransferGrpcService"/>.</summary>
    public static IFileTransferBuilder AddGrpcUploadService(
        this IFileTransferBuilder builder,
        Action<GrpcUploadServiceOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new GrpcUploadServiceOptions();
        configure(options);
        return builder.AddGrpcUploadService(options);
    }

    /// <summary>Registers gRPC server services, <see cref="IGrpcUploadExecutor"/>, and configuration for the turnkey <see cref="FileTransferGrpcService"/>.</summary>
    public static IFileTransferBuilder AddGrpcUploadService(
        this IFileTransferBuilder builder,
        GrpcUploadServiceOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.PipelineName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.TargetName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.AuthorizationPolicy);
        options.Limits?.Validate();

        var copy = new GrpcUploadServiceOptions
        {
            PipelineName = options.PipelineName,
            TargetName = options.TargetName,
            DownloadTargetName = options.DownloadTargetName,
            AuthorizationPolicy = options.AuthorizationPolicy,
            Limits = options.Limits,
        };

        builder.AddGrpcUploads();
        builder.Services.AddGrpc();
        builder.Services.RemoveAll<GrpcUploadServiceOptions>();
        builder.Services.AddSingleton(copy);
        return builder;
    }

    /// <summary>Maps the turnkey <see cref="FileTransferGrpcService"/>, validates its pipeline and target at startup, and enforces its configured authorization policy.</summary>
    public static GrpcServiceEndpointConventionBuilder MapGrpcValidatedUpload(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var options = endpoints.ServiceProvider.GetService<GrpcUploadServiceOptions>()
                      ?? throw new InvalidOperationException(
                          "gRPC upload service options are not registered. Call AddGrpcUploadService(...) inside AddFileTransfer(...).");

        ValidateRegistrations(endpoints.ServiceProvider, options);

        return endpoints.MapGrpcService<FileTransferGrpcService>()
            .RequireAuthorization(options.AuthorizationPolicy)
            .RequireAuthorization();
    }

    private static void ValidateRegistrations(
        IServiceProvider serviceProvider,
        GrpcUploadServiceOptions options)
    {
        if (serviceProvider.GetService<IServiceProviderIsKeyedService>() is { } keyedServices)
        {
            if (!keyedServices.IsKeyedService(typeof(UploadPipeline), options.PipelineName))
            {
                throw new InvalidOperationException(
                    $"No upload pipeline ({nameof(UploadPipeline)}) is registered with the name '{options.PipelineName}'.");
            }

            if (!keyedServices.IsKeyedService(typeof(IUploadStorage), options.TargetName))
            {
                throw new InvalidOperationException(
                    $"No upload target ({nameof(IUploadStorage)}) is registered with the name '{options.TargetName}'.");
            }

            if (!string.IsNullOrWhiteSpace(options.DownloadTargetName)
                && !keyedServices.IsKeyedService(typeof(IDownloadStorage), options.DownloadTargetName))
            {
                throw new InvalidOperationException(
                    $"No download target ({nameof(IDownloadStorage)}) is registered with the name '{options.DownloadTargetName}'.");
            }
        }

        serviceProvider.GetService<IFileTransferRegistry>()?.ValidatePipeline(options.PipelineName);
    }
}
