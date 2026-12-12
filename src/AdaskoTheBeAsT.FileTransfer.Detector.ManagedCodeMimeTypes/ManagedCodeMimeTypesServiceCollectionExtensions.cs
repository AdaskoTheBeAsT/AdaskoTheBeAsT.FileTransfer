using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes;

public static class ManagedCodeMimeTypesServiceCollectionExtensions
{
    /// <summary>Configures ManagedCode.MimeTypes MIME detection for the upload pipeline being built, replacing any previously registered detectors.</summary>
    public static IUploadPipelineBuilder UseManagedCodeMimeTypesMimeDetector(
        this IUploadPipelineBuilder builder,
        ManagedCodeMimeTypesUploadMimeDetectorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var detector = new ManagedCodeMimeTypesUploadMimeDetector(CopyOptions(options ?? new()));
        return builder.UseMimeDetector(_ => detector);
    }

    /// <summary>Configures ManagedCode.MimeTypes MIME detection for the upload pipeline using options resolved from <see cref="IServiceProvider"/>, replacing any previously registered detectors.</summary>
    public static IUploadPipelineBuilder UseManagedCodeMimeTypesMimeDetector(
        this IUploadPipelineBuilder builder,
        Func<IServiceProvider, ManagedCodeMimeTypesUploadMimeDetectorOptions> optionsFactory)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(optionsFactory);
        return builder.UseMimeDetector(provider => new ManagedCodeMimeTypesUploadMimeDetector(
            optionsFactory(provider) ?? throw new InvalidOperationException(
                "The ManagedCode.MimeTypes MIME detector options factory returned null.")));
    }

    /// <summary>Adds ManagedCode.MimeTypes MIME detection to the upload pipeline being built for multi-detector composition.</summary>
    public static IUploadPipelineBuilder AddManagedCodeMimeTypesMimeDetector(
        this IUploadPipelineBuilder builder,
        ManagedCodeMimeTypesUploadMimeDetectorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var detector = new ManagedCodeMimeTypesUploadMimeDetector(CopyOptions(options ?? new()));
        return builder.AddMimeDetector(_ => detector);
    }

    /// <summary>Adds ManagedCode.MimeTypes MIME detection to the upload pipeline using options resolved from <see cref="IServiceProvider"/> for multi-detector composition.</summary>
    public static IUploadPipelineBuilder AddManagedCodeMimeTypesMimeDetector(
        this IUploadPipelineBuilder builder,
        Func<IServiceProvider, ManagedCodeMimeTypesUploadMimeDetectorOptions> optionsFactory)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(optionsFactory);
        return builder.AddMimeDetector(provider => new ManagedCodeMimeTypesUploadMimeDetector(
            optionsFactory(provider) ?? throw new InvalidOperationException(
                "The ManagedCode.MimeTypes MIME detector options factory returned null.")));
    }

    /// <summary>Registers a ManagedCode.MimeTypes MIME detector under the name of an upload pipeline.</summary>
    public static IServiceCollection AddManagedCodeMimeTypesUploadMimeDetector(
        this IServiceCollection services,
        string name,
        ManagedCodeMimeTypesUploadMimeDetectorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return services.AddKeyedSingleton<IUploadMimeDetector>(
            name,
            new ManagedCodeMimeTypesUploadMimeDetector(CopyOptions(options ?? new())));
    }

    private static ManagedCodeMimeTypesUploadMimeDetectorOptions CopyOptions(
        ManagedCodeMimeTypesUploadMimeDetectorOptions options) => new()
    {
        InspectionBytes = options.InspectionBytes,
    };
}
