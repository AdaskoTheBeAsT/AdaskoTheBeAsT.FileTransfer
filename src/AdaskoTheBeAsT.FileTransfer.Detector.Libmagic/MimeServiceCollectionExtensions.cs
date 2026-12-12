using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;

public static class MimeServiceCollectionExtensions
{
    /// <summary>Configures libmagic MIME detection for the upload pipeline being built, replacing any previously registered detectors.</summary>
    public static IUploadPipelineBuilder UseLibmagicMimeDetector(
        this IUploadPipelineBuilder builder,
        LibmagicUploadMimeDetectorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var copy = new LibmagicUploadMimeDetectorOptions
        {
            InspectionBytes = (options ?? new()).InspectionBytes,
        };
        _ = new LibmagicUploadMimeDetector(copy);
        return builder.UseMimeDetector(_ => new LibmagicUploadMimeDetector(copy));
    }

    /// <summary>Configures libmagic MIME detection for the upload pipeline using options resolved from <see cref="IServiceProvider"/>, replacing any previously registered detectors.</summary>
    public static IUploadPipelineBuilder UseLibmagicMimeDetector(
        this IUploadPipelineBuilder builder,
        Func<IServiceProvider, LibmagicUploadMimeDetectorOptions> optionsFactory)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(optionsFactory);
        return builder.UseMimeDetector(provider => new LibmagicUploadMimeDetector(
            optionsFactory(provider) ??
            throw new InvalidOperationException("The libmagic MIME detector options factory returned null.")));
    }

    /// <summary>Adds libmagic MIME detection to the upload pipeline being built for multi-detector composition.</summary>
    public static IUploadPipelineBuilder AddLibmagicMimeDetector(
        this IUploadPipelineBuilder builder,
        LibmagicUploadMimeDetectorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var copy = new LibmagicUploadMimeDetectorOptions
        {
            InspectionBytes = (options ?? new()).InspectionBytes,
        };
        _ = new LibmagicUploadMimeDetector(copy);
        return builder.AddMimeDetector(_ => new LibmagicUploadMimeDetector(copy));
    }

    /// <summary>Adds libmagic MIME detection to the upload pipeline using options resolved from <see cref="IServiceProvider"/> for multi-detector composition.</summary>
    public static IUploadPipelineBuilder AddLibmagicMimeDetector(
        this IUploadPipelineBuilder builder,
        Func<IServiceProvider, LibmagicUploadMimeDetectorOptions> optionsFactory)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(optionsFactory);
        return builder.AddMimeDetector(provider => new LibmagicUploadMimeDetector(
            optionsFactory(provider) ??
            throw new InvalidOperationException("The libmagic MIME detector options factory returned null.")));
    }

    /// <summary>Registers a libmagic MIME detector under the name of an upload pipeline.</summary>
    public static IServiceCollection AddLibmagicUploadMimeDetector(
        this IServiceCollection services,
        string name,
        LibmagicUploadMimeDetectorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return services.AddKeyedSingleton<IUploadMimeDetector>(name, new LibmagicUploadMimeDetector(options ?? new()));
    }
}
