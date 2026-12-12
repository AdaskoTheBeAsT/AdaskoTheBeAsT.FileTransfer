using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Detector.FileSignatures;

public static class FileSignaturesServiceCollectionExtensions
{
    /// <summary>Configures FileSignatures MIME detection for the upload pipeline being built, replacing any previously registered detectors.</summary>
    public static IUploadPipelineBuilder UseFileSignaturesMimeDetector(
        this IUploadPipelineBuilder builder,
        FileSignaturesUploadMimeDetectorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var detector = new FileSignaturesUploadMimeDetector(CopyOptions(options ?? new()));
        return builder.UseMimeDetector(_ => detector);
    }

    /// <summary>Configures FileSignatures MIME detection for the upload pipeline using options resolved from <see cref="IServiceProvider"/>, replacing any previously registered detectors.</summary>
    public static IUploadPipelineBuilder UseFileSignaturesMimeDetector(
        this IUploadPipelineBuilder builder,
        Func<IServiceProvider, FileSignaturesUploadMimeDetectorOptions> optionsFactory)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(optionsFactory);
        return builder.UseMimeDetector(provider => new FileSignaturesUploadMimeDetector(
            optionsFactory(provider) ??
            throw new InvalidOperationException("The FileSignatures MIME detector options factory returned null.")));
    }

    /// <summary>Adds FileSignatures MIME detection to the upload pipeline being built for multi-detector composition.</summary>
    public static IUploadPipelineBuilder AddFileSignaturesMimeDetector(
        this IUploadPipelineBuilder builder,
        FileSignaturesUploadMimeDetectorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var detector = new FileSignaturesUploadMimeDetector(CopyOptions(options ?? new()));
        return builder.AddMimeDetector(_ => detector);
    }

    /// <summary>Adds FileSignatures MIME detection to the upload pipeline using options resolved from <see cref="IServiceProvider"/> for multi-detector composition.</summary>
    public static IUploadPipelineBuilder AddFileSignaturesMimeDetector(
        this IUploadPipelineBuilder builder,
        Func<IServiceProvider, FileSignaturesUploadMimeDetectorOptions> optionsFactory)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(optionsFactory);
        return builder.AddMimeDetector(provider => new FileSignaturesUploadMimeDetector(
            optionsFactory(provider) ??
            throw new InvalidOperationException("The FileSignatures MIME detector options factory returned null.")));
    }

    /// <summary>Registers a FileSignatures MIME detector under the name of an upload pipeline.</summary>
    public static IServiceCollection AddFileSignaturesUploadMimeDetector(
        this IServiceCollection services,
        string name,
        FileSignaturesUploadMimeDetectorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return services.AddKeyedSingleton<IUploadMimeDetector>(
            name,
            new FileSignaturesUploadMimeDetector(CopyOptions(options ?? new())));
    }

    private static FileSignaturesUploadMimeDetectorOptions
        CopyOptions(FileSignaturesUploadMimeDetectorOptions options) => new()
    {
        InspectionBytes = options.InspectionBytes,
        MaxOfficeOpenXmlManifestBytes = options.MaxOfficeOpenXmlManifestBytes,
        Formats = options.Formats is null ? null : [.. options.Formats],
    };
}
