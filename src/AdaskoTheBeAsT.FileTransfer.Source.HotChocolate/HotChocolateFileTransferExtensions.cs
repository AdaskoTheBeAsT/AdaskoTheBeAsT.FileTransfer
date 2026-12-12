using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using HotChocolate.Execution.Configuration;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AdaskoTheBeAsT.FileTransfer.Source.HotChocolate;

public static class HotChocolateFileTransferExtensions
{
    /// <summary>Registers <see cref="IHotChocolateUploadExecutor"/> so GraphQL mutations can run uploads through FileTransfer pipelines.</summary>
    public static IFileTransferBuilder AddHotChocolateUploads(this IFileTransferBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddScoped<IHotChocolateUploadExecutor>(sp =>
            new HotChocolateUploadExecutor(sp, sp.GetService<HotChocolateUploadOptions>()));
        return builder;
    }

    /// <summary>Registers <see cref="IHotChocolateUploadExecutor"/> with default pipeline, target, and limit options.</summary>
    public static IFileTransferBuilder AddHotChocolateUploads(
        this IFileTransferBuilder builder,
        Action<HotChocolateUploadOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new HotChocolateUploadOptions();
        configure(options);
        return builder.AddHotChocolateUploads(options);
    }

    /// <summary>Registers <see cref="IHotChocolateUploadExecutor"/> with default pipeline, target, and limit options.</summary>
    public static IFileTransferBuilder AddHotChocolateUploads(
        this IFileTransferBuilder builder,
        HotChocolateUploadOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.PipelineName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.TargetName);
        options.Limits?.Validate();

        var copy = new HotChocolateUploadOptions
        {
            PipelineName = options.PipelineName,
            TargetName = options.TargetName,
            Limits = options.Limits,
        };

        builder.AddHotChocolateUploads();
        builder.Services.RemoveAll<HotChocolateUploadOptions>();
        builder.Services.AddSingleton(copy);
        return builder;
    }

    /// <summary>Registers the HotChocolate <see cref="UploadType"/> scalar, optional <see cref="HotChocolateUploadErrorFilter"/>, and startup validation for configured FileTransfer defaults.</summary>
    public static IRequestExecutorBuilder AddFileTransferUploads(
        this IRequestExecutorBuilder builder,
        bool registerErrorFilter = true)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddType<UploadType>();
        if (registerErrorFilter)
        {
            builder.AddErrorFilter<HotChocolateUploadErrorFilter>();
        }

        builder.ConfigureSchema((
            sp,
            _) => ValidateRegistrations(sp.GetRootServiceProvider()));
        return builder;
    }

    private static void ValidateRegistrations(IServiceProvider serviceProvider)
    {
        var options = serviceProvider.GetService<HotChocolateUploadOptions>();
        if (options is null)
        {
            return;
        }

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
        }

        serviceProvider.GetService<IFileTransferRegistry>()?.ValidatePipeline(options.PipelineName);
    }
}
