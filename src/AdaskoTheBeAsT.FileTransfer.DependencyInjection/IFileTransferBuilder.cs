using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection;

/// <summary>Fluent builder for registering named staging directories, validation pipelines, sources, and storage targets.</summary>
public interface IFileTransferBuilder
{
    /// <summary>The underlying service collection.</summary>
    IServiceCollection Services { get; }

    /// <summary>Registers a named staging directory and admission budget that one or more pipelines can share.</summary>
    IFileTransferBuilder AddStaging(
        string name,
        UploadStagingOptions options);

    /// <summary>Registers a named staging directory and admission budget created from <see cref="IServiceProvider"/>.</summary>
    IFileTransferBuilder AddStaging(
        string name,
        Func<IServiceProvider, UploadStagingOptions> optionsFactory);

    /// <summary>Replaces a named staging registration, typically for test overrides.</summary>
    IFileTransferBuilder ReplaceStaging(
        string name,
        UploadStagingOptions options);

    /// <summary>Replaces a named staging registration using a factory, typically for test overrides.</summary>
    IFileTransferBuilder ReplaceStaging(
        string name,
        Func<IServiceProvider, UploadStagingOptions> optionsFactory);

    /// <summary>Registers a named validation pipeline and validates that all required stages are configured.</summary>
    IFileTransferBuilder AddPipeline(
        string name,
        Action<IUploadPipelineBuilder> configure);

    /// <summary>Registers the default validation pipeline under <see cref="FileTransferDefaults.DefaultPipelineName"/>.</summary>
    IFileTransferBuilder AddDefaultPipeline(Action<IUploadPipelineBuilder> configure);

    /// <summary>Replaces a named validation pipeline registration, typically for test overrides.</summary>
    IFileTransferBuilder ReplacePipeline(
        string name,
        Action<IUploadPipelineBuilder> configure);

    /// <summary>Registers a named upload target (<see cref="IUploadStorage"/>).</summary>
    IFileTransferBuilder AddTarget(
        string name,
        Func<IServiceProvider, IUploadStorage> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton);

    /// <summary>Registers a named upload target resolved by type.</summary>
    IFileTransferBuilder AddTarget<TStorage>(
        string name,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TStorage : class, IUploadStorage;

    /// <summary>Replaces a named upload target registration, typically for test overrides.</summary>
    IFileTransferBuilder ReplaceTarget(
        string name,
        Func<IServiceProvider, IUploadStorage> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton);

    /// <summary>Replaces a named upload target registration by type, typically for test overrides.</summary>
    IFileTransferBuilder ReplaceTarget<TStorage>(
        string name,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TStorage : class, IUploadStorage;

    /// <summary>Registers a named standalone download target (<see cref="IDownloadStorage"/>).</summary>
    IFileTransferBuilder AddDownloadTarget(
        string name,
        Func<IServiceProvider, IDownloadStorage> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton);

    /// <summary>Registers a named standalone download target resolved by type.</summary>
    IFileTransferBuilder AddDownloadTarget<TStorage>(
        string name,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TStorage : class, IDownloadStorage;

    /// <summary>Replaces a named download target registration, typically for test overrides.</summary>
    IFileTransferBuilder ReplaceDownloadTarget(
        string name,
        Func<IServiceProvider, IDownloadStorage> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton);

    /// <summary>Replaces a named download target registration by type, typically for test overrides.</summary>
    IFileTransferBuilder ReplaceDownloadTarget<TStorage>(
        string name,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TStorage : class, IDownloadStorage;

    /// <summary>Registers a named upload-only composite target (<see cref="IUploadStorage"/>) backed by multiple storage targets.</summary>
    IFileTransferBuilder AddCompositeUploadTarget(
        string name,
        Action<ICompositeUploadTargetBuilder> configure);

    /// <summary>Replaces a named upload-only composite target registration.</summary>
    IFileTransferBuilder ReplaceCompositeUploadTarget(
        string name,
        Action<ICompositeUploadTargetBuilder> configure);

    /// <summary>Registers a named failover composite download target (<see cref="IDownloadStorage"/>) backed by multiple download targets.</summary>
    IFileTransferBuilder AddCompositeDownloadTarget(
        string name,
        Action<ICompositeDownloadTargetBuilder> configure);

    /// <summary>Replaces a named failover composite download target registration.</summary>
    IFileTransferBuilder ReplaceCompositeDownloadTarget(
        string name,
        Action<ICompositeDownloadTargetBuilder> configure);

    /// <summary>
    /// Registers a named composite storage target configurable for either upload-only (<see cref="CompositeStorageMode.UploadOnly"/>)
    /// or upload plus failover download (<see cref="CompositeStorageMode.UploadAndFailoverDownload"/>, default).
    /// </summary>
    IFileTransferBuilder AddCompositeTarget(
        string name,
        Action<ICompositeTargetBuilder> configure);

    /// <summary>Replaces a named composite storage target registration.</summary>
    IFileTransferBuilder ReplaceCompositeTarget(
        string name,
        Action<ICompositeTargetBuilder> configure);
}

/// <summary>Fluent builder for configuring staging, MIME policy, MIME detection, and malware scanning for a named pipeline.</summary>
public interface IUploadPipelineBuilder
{
    /// <summary>The unique name of the pipeline being configured.</summary>
    string Name { get; }

    /// <summary>The underlying service collection.</summary>
    IServiceCollection Services { get; }

    /// <summary>Uses a shared named staging registration added via <see cref="IFileTransferBuilder.AddStaging(string, UploadStagingOptions)"/>.</summary>
    IUploadPipelineBuilder UseStaging(string stagingName);

    /// <summary>Uses a dedicated staging directory owned by this pipeline.</summary>
    IUploadPipelineBuilder UseStaging(UploadStagingOptions options);

    /// <summary>Uses a dedicated staging directory resolved from <see cref="IServiceProvider"/>.</summary>
    IUploadPipelineBuilder UseStaging(Func<IServiceProvider, UploadStagingOptions> optionsFactory);

    /// <summary>Uses an existing <see cref="UploadStaging"/> instance.</summary>
    IUploadPipelineBuilder UseStaging(UploadStaging staging);

    /// <summary>Configures the allowed MIME policy for this pipeline.</summary>
    IUploadPipelineBuilder UseMimePolicy(UploadMimePolicyOptions options);

    /// <summary>Configures the allowed MIME policy resolved from <see cref="IServiceProvider"/>.</summary>
    IUploadPipelineBuilder UseMimePolicy(Func<IServiceProvider, UploadMimePolicyOptions> optionsFactory);

    /// <summary>Configures exact allowed MIME media types (without parameters or wildcards) for this pipeline.</summary>
    IUploadPipelineBuilder AllowMimeTypes(params string[] allowedMimeTypes);

    /// <summary>
    /// Controls whether the pipeline rejects uploads whose file name extension is missing or
    /// does not match the detected MIME type.
    /// </summary>
    IUploadPipelineBuilder RequireMimeExtensionMatch(bool require = true);

    /// <summary>Configures a single MIME detector for this pipeline using a factory, replacing any previously registered detectors.</summary>
    IUploadPipelineBuilder UseMimeDetector(
        Func<IServiceProvider, IUploadMimeDetector> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton);

    /// <summary>Configures a single MIME detector for this pipeline by type, replacing any previously registered detectors.</summary>
    IUploadPipelineBuilder UseMimeDetector<TDetector>(ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TDetector : class, IUploadMimeDetector;

    /// <summary>Adds a MIME detector to this pipeline using a factory; multiple detectors are combined via <see cref="CompositeUploadMimeDetector"/>.</summary>
    IUploadPipelineBuilder AddMimeDetector(
        Func<IServiceProvider, IUploadMimeDetector> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton);

    /// <summary>Adds a MIME detector to this pipeline by type; multiple detectors are combined via <see cref="CompositeUploadMimeDetector"/>.</summary>
    IUploadPipelineBuilder AddMimeDetector<TDetector>(ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TDetector : class, IUploadMimeDetector;

    /// <summary>Sets how multiple MIME detectors execute (sequentially or in parallel).</summary>
    IUploadPipelineBuilder UseMimeDetectorExecutionMode(UploadExecutionMode executionMode);

    /// <summary>Configures multiple MIME detectors to execute in parallel.</summary>
    IUploadPipelineBuilder UseParallelMimeDetectors();

    /// <summary>Sets how results from multiple MIME detectors are combined.</summary>
    IUploadPipelineBuilder UseMimeDetectionStrategy(UploadMimeDetectionStrategy strategy);

    /// <summary>Configures composite options used when multiple MIME detectors are registered on this pipeline.</summary>
    IUploadPipelineBuilder ConfigureCompositeMimeDetector(CompositeUploadMimeDetectorOptions options);

    /// <summary>Configures a single malware scanner for this pipeline using a factory, replacing any previously registered scanners.</summary>
    IUploadPipelineBuilder UseScanner(
        Func<IServiceProvider, IUploadScanner> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton);

    /// <summary>Configures a single malware scanner for this pipeline by type, replacing any previously registered scanners.</summary>
    IUploadPipelineBuilder UseScanner<TScanner>(ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TScanner : class, IUploadScanner;

    /// <summary>Adds a malware scanner to this pipeline using a factory; multiple scanners are combined via <see cref="CompositeUploadScanner"/>.</summary>
    IUploadPipelineBuilder AddScanner(
        Func<IServiceProvider, IUploadScanner> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton);

    /// <summary>Adds a malware scanner to this pipeline by type; multiple scanners are combined via <see cref="CompositeUploadScanner"/>.</summary>
    IUploadPipelineBuilder AddScanner<TScanner>(ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TScanner : class, IUploadScanner;

    /// <summary>Sets how multiple malware scanners execute (sequentially or in parallel).</summary>
    IUploadPipelineBuilder UseScannerExecutionMode(UploadExecutionMode executionMode);

    /// <summary>Configures multiple malware scanners to execute in parallel.</summary>
    IUploadPipelineBuilder UseParallelScanners(bool cancelOnFirstNonClean = false);

    /// <summary>Configures composite options used when multiple malware scanners are registered on this pipeline.</summary>
    IUploadPipelineBuilder ConfigureCompositeScanner(CompositeUploadScannerOptions options);
}
