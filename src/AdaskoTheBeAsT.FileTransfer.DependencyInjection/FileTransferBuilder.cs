using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection;

internal sealed record UploadPipelineComponentKey(string PipelineName);

internal sealed record UploadPipelineComponentItemKey(
    string PipelineName,
    int Index);

internal sealed class FileTransferBuilder(
    IServiceCollection services,
    FileTransferRegistry registry) : IFileTransferBuilder
{
    public IServiceCollection Services { get; } = services;

    public IFileTransferBuilder AddStaging(
        string name,
        UploadStagingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateStagingOptions(options);
        var copy = CopyStagingOptions(options);
        return RegisterStagingCore(name, _ => copy, allowReplace: false);
    }

    public IFileTransferBuilder AddStaging(
        string name,
        Func<IServiceProvider, UploadStagingOptions> optionsFactory) =>
        RegisterStagingCore(name, optionsFactory, allowReplace: false);

    public IFileTransferBuilder ReplaceStaging(
        string name,
        UploadStagingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateStagingOptions(options);
        var copy = CopyStagingOptions(options);
        return RegisterStagingCore(name, _ => copy, allowReplace: true);
    }

    public IFileTransferBuilder ReplaceStaging(
        string name,
        Func<IServiceProvider, UploadStagingOptions> optionsFactory) =>
        RegisterStagingCore(name, optionsFactory, allowReplace: true);

    public IFileTransferBuilder AddPipeline(
        string name,
        Action<IUploadPipelineBuilder> configure) =>
        RegisterPipelineCore(name, configure, allowReplace: false);

    public IFileTransferBuilder AddDefaultPipeline(Action<IUploadPipelineBuilder> configure) =>
        AddPipeline(FileTransferDefaults.DefaultPipelineName, configure);

    public IFileTransferBuilder ReplacePipeline(
        string name,
        Action<IUploadPipelineBuilder> configure) =>
        RegisterPipelineCore(name, configure, allowReplace: true);

    public IFileTransferBuilder AddTarget(
        string name,
        Func<IServiceProvider, IUploadStorage> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton) =>
        RegisterTargetFactory(name, factory, lifetime, allowReplace: false);

    public IFileTransferBuilder AddTarget<TStorage>(
        string name,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TStorage : class, IUploadStorage =>
        RegisterTargetType<TStorage>(name, lifetime, allowReplace: false);

    public IFileTransferBuilder ReplaceTarget(
        string name,
        Func<IServiceProvider, IUploadStorage> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton) =>
        RegisterTargetFactory(name, factory, lifetime, allowReplace: true);

    public IFileTransferBuilder ReplaceTarget<TStorage>(
        string name,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TStorage : class, IUploadStorage =>
        RegisterTargetType<TStorage>(name, lifetime, allowReplace: true);

    public IFileTransferBuilder AddDownloadTarget(
        string name,
        Func<IServiceProvider, IDownloadStorage> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton) =>
        RegisterDownloadTargetFactory(name, factory, lifetime, allowReplace: false);

    public IFileTransferBuilder AddDownloadTarget<TStorage>(
        string name,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TStorage : class, IDownloadStorage =>
        RegisterDownloadTargetType<TStorage>(name, lifetime, allowReplace: false);

    public IFileTransferBuilder ReplaceDownloadTarget(
        string name,
        Func<IServiceProvider, IDownloadStorage> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton) =>
        RegisterDownloadTargetFactory(name, factory, lifetime, allowReplace: true);

    public IFileTransferBuilder ReplaceDownloadTarget<TStorage>(
        string name,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TStorage : class, IDownloadStorage =>
        RegisterDownloadTargetType<TStorage>(name, lifetime, allowReplace: true);

    public IFileTransferBuilder AddCompositeUploadTarget(
        string name,
        Action<ICompositeUploadTargetBuilder> configure) =>
        RegisterCompositeUploadTargetCore(name, configure, allowReplace: false);

    public IFileTransferBuilder ReplaceCompositeUploadTarget(
        string name,
        Action<ICompositeUploadTargetBuilder> configure) =>
        RegisterCompositeUploadTargetCore(name, configure, allowReplace: true);

    public IFileTransferBuilder AddCompositeDownloadTarget(
        string name,
        Action<ICompositeDownloadTargetBuilder> configure) =>
        RegisterCompositeDownloadTargetCore(name, configure, allowReplace: false);

    public IFileTransferBuilder ReplaceCompositeDownloadTarget(
        string name,
        Action<ICompositeDownloadTargetBuilder> configure) =>
        RegisterCompositeDownloadTargetCore(name, configure, allowReplace: true);

    public IFileTransferBuilder AddCompositeTarget(
        string name,
        Action<ICompositeTargetBuilder> configure) =>
        RegisterCompositeTargetCore(name, configure, allowReplace: false);

    public IFileTransferBuilder ReplaceCompositeTarget(
        string name,
        Action<ICompositeTargetBuilder> configure) =>
        RegisterCompositeTargetCore(name, configure, allowReplace: true);

    private IFileTransferBuilder RegisterStagingCore(
        string name,
        Func<IServiceProvider, UploadStagingOptions> optionsFactory,
        bool allowReplace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(optionsFactory);

        if (allowReplace)
        {
            RemoveKeyed(Services, typeof(UploadStaging), name);
            registry.ReplaceStaging(name);
        }
        else
        {
            registry.RegisterStaging(name);
        }

        Services.AddKeyedSingleton<UploadStaging>(
            name,
            (
                provider,
                _) =>
            {
                var resolved = optionsFactory(provider)
                               ?? throw new InvalidOperationException(
                                   $"The staging options factory for '{name}' returned null.");
                return new UploadStaging(resolved);
            });
        return this;
    }

    private IFileTransferBuilder RegisterPipelineCore(
        string name,
        Action<IUploadPipelineBuilder> configure,
        bool allowReplace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);

        if (!allowReplace)
        {
            registry.EnsurePipelineNotRegistered(name);
        }

        var pipelineBuilder = new UploadPipelineBuilder(name, Services);
        configure(pipelineBuilder);
        var registration = pipelineBuilder.Commit(allowReplace);
        registry.RecordPipeline(registration, allowReplace);
        return this;
    }

    private IFileTransferBuilder RegisterTargetFactory(
        string name,
        Func<IServiceProvider, IUploadStorage> factory,
        ServiceLifetime lifetime,
        bool allowReplace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);
        ValidateLifetime(lifetime);

        if (allowReplace)
        {
            RemoveKeyed(Services, typeof(IUploadStorage), name);
            RemoveCompositeMembers(Services, typeof(IUploadStorage), name);
            registry.ReplaceTarget(name);
            registry.RemoveCompositeUploadTarget(name);
        }
        else
        {
            registry.RegisterTarget(name);
        }

        Services.Add(
            new ServiceDescriptor(
                typeof(IUploadStorage),
                name,
                (
                        provider,
                        _) => factory(provider)
                              ?? throw new InvalidOperationException(
                                  $"The upload target factory for '{name}' returned null."),
                lifetime));
        return this;
    }

    private IFileTransferBuilder RegisterTargetType<TStorage>(
        string name,
        ServiceLifetime lifetime,
        bool allowReplace)
        where TStorage : class, IUploadStorage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ValidateLifetime(lifetime);

        if (allowReplace)
        {
            RemoveKeyed(Services, typeof(IUploadStorage), name);
            RemoveCompositeMembers(Services, typeof(IUploadStorage), name);
            registry.ReplaceTarget(name);
            registry.RemoveCompositeUploadTarget(name);
        }
        else
        {
            registry.RegisterTarget(name);
        }

        Services.Add(new ServiceDescriptor(typeof(IUploadStorage), name, typeof(TStorage), lifetime));
        return this;
    }

    private IFileTransferBuilder RegisterDownloadTargetFactory(
        string name,
        Func<IServiceProvider, IDownloadStorage> factory,
        ServiceLifetime lifetime,
        bool allowReplace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);
        ValidateLifetime(lifetime);

        if (allowReplace)
        {
            RemoveKeyed(Services, typeof(IDownloadStorage), name);
            RemoveCompositeMembers(Services, typeof(IDownloadStorage), name);
            registry.ReplaceDownloadTarget(name);
            registry.RemoveCompositeDownloadTarget(name);
        }
        else
        {
            registry.RegisterDownloadTarget(name);
        }

        Services.Add(
            new ServiceDescriptor(
                typeof(IDownloadStorage),
                name,
                (
                        provider,
                        _) => factory(provider)
                              ?? throw new InvalidOperationException(
                                  $"The download target factory for '{name}' returned null."),
                lifetime));
        return this;
    }

    private IFileTransferBuilder RegisterDownloadTargetType<TStorage>(
        string name,
        ServiceLifetime lifetime,
        bool allowReplace)
        where TStorage : class, IDownloadStorage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ValidateLifetime(lifetime);

        if (allowReplace)
        {
            RemoveKeyed(Services, typeof(IDownloadStorage), name);
            RemoveCompositeMembers(Services, typeof(IDownloadStorage), name);
            registry.ReplaceDownloadTarget(name);
            registry.RemoveCompositeDownloadTarget(name);
        }
        else
        {
            registry.RegisterDownloadTarget(name);
        }

        Services.Add(new ServiceDescriptor(typeof(IDownloadStorage), name, typeof(TStorage), lifetime));
        return this;
    }

    internal static void RemoveKeyed(
        IServiceCollection services,
        Type serviceType,
        object serviceKey)
    {
        for (var i = services.Count - 1; i >= 0; i--)
        {
            var descriptor = services[i];
            if (descriptor.IsKeyedService
                && descriptor.ServiceType == serviceType
                && Equals(descriptor.ServiceKey, serviceKey))
            {
                services.RemoveAt(i);
            }
        }
    }

    private IFileTransferBuilder RegisterCompositeUploadTargetCore(
        string name,
        Action<ICompositeUploadTargetBuilder> configure,
        bool allowReplace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new CompositeUploadTargetBuilder(name, Services);
        configure(builder);
        builder.Commit(registry, allowReplace);
        return this;
    }

    private IFileTransferBuilder RegisterCompositeDownloadTargetCore(
        string name,
        Action<ICompositeDownloadTargetBuilder> configure,
        bool allowReplace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new CompositeDownloadTargetBuilder(name, Services);
        configure(builder);
        builder.Commit(registry, allowReplace);
        return this;
    }

    private IFileTransferBuilder RegisterCompositeTargetCore(
        string name,
        Action<ICompositeTargetBuilder> configure,
        bool allowReplace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new CompositeTargetBuilder(name, Services);
        configure(builder);
        builder.Commit(registry, allowReplace);
        return this;
    }

    internal static void RemoveCompositeMembers(
        IServiceCollection services,
        Type serviceType,
        string compositeName)
    {
        for (var i = services.Count - 1; i >= 0; i--)
        {
            var descriptor = services[i];
            if (descriptor.IsKeyedService
                && descriptor.ServiceType == serviceType
                && descriptor.ServiceKey is CompositeStorageMemberKey key
                && string.Equals(key.CompositeName, compositeName, StringComparison.Ordinal))
            {
                services.RemoveAt(i);
            }
        }
    }

    internal static ServiceLifetime FindKeyedLifetime(
        IServiceCollection services,
        Type serviceType,
        object serviceKey)
    {
        for (var i = services.Count - 1; i >= 0; i--)
        {
            var descriptor = services[i];
            if (descriptor.IsKeyedService
                && descriptor.ServiceType == serviceType
                && Equals(descriptor.ServiceKey, serviceKey))
            {
                return descriptor.Lifetime;
            }
        }

        return ServiceLifetime.Singleton;
    }

    internal static ServiceLifetime NarrowestLifetime(
        ServiceLifetime first,
        ServiceLifetime second)
    {
        if (first == ServiceLifetime.Transient || second == ServiceLifetime.Transient)
        {
            return ServiceLifetime.Transient;
        }

        if (first == ServiceLifetime.Scoped || second == ServiceLifetime.Scoped)
        {
            return ServiceLifetime.Scoped;
        }

        return ServiceLifetime.Singleton;
    }

    internal static void RemovePipelineComponents(
        IServiceCollection services,
        Type serviceType,
        string pipelineName)
    {
        for (var i = services.Count - 1; i >= 0; i--)
        {
            var descriptor = services[i];
            if (!descriptor.IsKeyedService || descriptor.ServiceType != serviceType)
            {
                continue;
            }

            if ((descriptor.ServiceKey is UploadPipelineComponentKey key && string.Equals(
                    key.PipelineName,
                    pipelineName,
                    StringComparison.Ordinal))
                || (descriptor.ServiceKey is UploadPipelineComponentItemKey itemKey && string.Equals(
                    itemKey.PipelineName,
                    pipelineName,
                    StringComparison.Ordinal)))
            {
                services.RemoveAt(i);
            }
        }
    }

    internal static void ValidateLifetime(ServiceLifetime lifetime)
    {
        if (!Enum.IsDefined(lifetime))
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime));
        }
    }

    internal static void ValidateStagingOptions(UploadStagingOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Directory);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.ByteBudget);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxConcurrent);
    }

    internal static UploadStagingOptions CopyStagingOptions(UploadStagingOptions options) => new()
    {
        Directory = options.Directory,
        ByteBudget = options.ByteBudget,
        MaxConcurrent = options.MaxConcurrent,
        ComputeSha256 = options.ComputeSha256,
    };
}

internal sealed class UploadPipelineBuilder(
    string name,
    IServiceCollection services) : IUploadPipelineBuilder
{
    private string? _sharedStagingName;
    private Func<IServiceProvider, UploadStaging>? _stagingFactory;
    private Func<IServiceProvider, UploadMimePolicyOptions>? _mimePolicyFactory;
    private bool? _requireExtensionMatchOverride;
    private readonly List<PipelineComponentDescriptor> _detectorDescriptors = [];
    private readonly List<PipelineComponentDescriptor> _scannerDescriptors = [];
    private UploadExecutionMode _detectorExecutionMode = UploadExecutionMode.Sequential;
    private UploadMimeDetectionStrategy _detectorStrategy = UploadMimeDetectionStrategy.Unanimous;
    private int _nonSeekableInspectionBytes = CompositeUploadMimeDetectorOptions.DefaultNonSeekableInspectionBytes;
    private UploadExecutionMode _scannerExecutionMode = UploadExecutionMode.Sequential;
    private bool _cancelOnFirstNonClean;
    private readonly UploadPipelineComponentKey _componentKey = new(name);

    public string Name { get; } = name;
    public IServiceCollection Services { get; } = services;

    public IUploadPipelineBuilder UseStaging(string stagingName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingName);
        _sharedStagingName = stagingName;
        _stagingFactory = null;
        return this;
    }

    public IUploadPipelineBuilder UseStaging(UploadStagingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        FileTransferBuilder.ValidateStagingOptions(options);
        var copy = FileTransferBuilder.CopyStagingOptions(options);
        _sharedStagingName = null;
        _stagingFactory = _ => new UploadStaging(copy);
        return this;
    }

    public IUploadPipelineBuilder UseStaging(Func<IServiceProvider, UploadStagingOptions> optionsFactory)
    {
        ArgumentNullException.ThrowIfNull(optionsFactory);
        _sharedStagingName = null;
        _stagingFactory = provider =>
        {
            var resolved = optionsFactory(provider)
                           ?? throw new InvalidOperationException(
                               $"The staging options factory for pipeline '{Name}' returned null.");
            return new UploadStaging(resolved);
        };
        return this;
    }

    public IUploadPipelineBuilder UseStaging(UploadStaging staging)
    {
        ArgumentNullException.ThrowIfNull(staging);
        _sharedStagingName = null;
        _stagingFactory = _ => staging;
        return this;
    }

    public IUploadPipelineBuilder UseMimePolicy(UploadMimePolicyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.AllowedMimeTypes);
        var copy = new UploadMimePolicyOptions
        {
            AllowedMimeTypes = [.. options.AllowedMimeTypes],
            RequireExtensionMatch = options.RequireExtensionMatch,
        };
        _ = new UploadMimePolicy(ValidationMimeDetector.Instance, copy);
        _mimePolicyFactory = _ => copy;
        _requireExtensionMatchOverride = null;
        return this;
    }

    public IUploadPipelineBuilder UseMimePolicy(Func<IServiceProvider, UploadMimePolicyOptions> optionsFactory)
    {
        ArgumentNullException.ThrowIfNull(optionsFactory);
        _mimePolicyFactory = provider =>
        {
            var resolved = optionsFactory(provider)
                           ?? throw new InvalidOperationException(
                               $"The MIME policy options factory for pipeline '{Name}' returned null.");
            ArgumentNullException.ThrowIfNull(resolved.AllowedMimeTypes);
            return new UploadMimePolicyOptions
            {
                AllowedMimeTypes = [.. resolved.AllowedMimeTypes],
                RequireExtensionMatch = resolved.RequireExtensionMatch,
            };
        };
        _requireExtensionMatchOverride = null;
        return this;
    }

    public IUploadPipelineBuilder AllowMimeTypes(params string[] allowedMimeTypes)
    {
        ArgumentNullException.ThrowIfNull(allowedMimeTypes);
        return UseMimePolicy(new UploadMimePolicyOptions { AllowedMimeTypes = [.. allowedMimeTypes] });
    }

    public IUploadPipelineBuilder RequireMimeExtensionMatch(bool require = true)
    {
        _requireExtensionMatchOverride = require;
        return this;
    }

    public IUploadPipelineBuilder UseMimeDetector(
        Func<IServiceProvider, IUploadMimeDetector> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
    {
        ArgumentNullException.ThrowIfNull(factory);
        FileTransferBuilder.ValidateLifetime(lifetime);
        _detectorDescriptors.Clear();
        return AddMimeDetector(factory, lifetime);
    }

    public IUploadPipelineBuilder UseMimeDetector<TDetector>(ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TDetector : class, IUploadMimeDetector
    {
        FileTransferBuilder.ValidateLifetime(lifetime);
        _detectorDescriptors.Clear();
        return AddMimeDetector<TDetector>(lifetime);
    }

    public IUploadPipelineBuilder AddMimeDetector(
        Func<IServiceProvider, IUploadMimeDetector> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
    {
        ArgumentNullException.ThrowIfNull(factory);
        FileTransferBuilder.ValidateLifetime(lifetime);
        _detectorDescriptors.Add(
            PipelineComponentDescriptor.FromFactory(
                provider => factory(provider)
                            ?? throw new InvalidOperationException(
                                $"The MIME detector factory for pipeline '{Name}' returned null."),
                lifetime));
        return this;
    }

    public IUploadPipelineBuilder AddMimeDetector<TDetector>(ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TDetector : class, IUploadMimeDetector
    {
        FileTransferBuilder.ValidateLifetime(lifetime);
        _detectorDescriptors.Add(PipelineComponentDescriptor.FromType(typeof(TDetector), lifetime));
        return this;
    }

    public IUploadPipelineBuilder UseMimeDetectorExecutionMode(UploadExecutionMode executionMode)
    {
        if (!Enum.IsDefined(executionMode))
        {
            throw new ArgumentOutOfRangeException(nameof(executionMode));
        }

        _detectorExecutionMode = executionMode;
        return this;
    }

    public IUploadPipelineBuilder UseParallelMimeDetectors() =>
        UseMimeDetectorExecutionMode(UploadExecutionMode.Parallel);

    public IUploadPipelineBuilder UseMimeDetectionStrategy(UploadMimeDetectionStrategy strategy)
    {
        if (!Enum.IsDefined(strategy))
        {
            throw new ArgumentOutOfRangeException(nameof(strategy));
        }

        _detectorStrategy = strategy;
        return this;
    }

    public IUploadPipelineBuilder ConfigureCompositeMimeDetector(CompositeUploadMimeDetectorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(options.ExecutionMode))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Unsupported execution mode.");
        }

        if (!Enum.IsDefined(options.Strategy))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Unsupported MIME detection strategy.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.NonSeekableInspectionBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            options.NonSeekableInspectionBytes,
            CompositeUploadMimeDetectorOptions.MaximumNonSeekableInspectionBytes);

        _detectorExecutionMode = options.ExecutionMode;
        _detectorStrategy = options.Strategy;
        _nonSeekableInspectionBytes = options.NonSeekableInspectionBytes;
        return this;
    }

    public IUploadPipelineBuilder UseScanner(
        Func<IServiceProvider, IUploadScanner> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
    {
        ArgumentNullException.ThrowIfNull(factory);
        FileTransferBuilder.ValidateLifetime(lifetime);
        _scannerDescriptors.Clear();
        return AddScanner(factory, lifetime);
    }

    public IUploadPipelineBuilder UseScanner<TScanner>(ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TScanner : class, IUploadScanner
    {
        FileTransferBuilder.ValidateLifetime(lifetime);
        _scannerDescriptors.Clear();
        return AddScanner<TScanner>(lifetime);
    }

    public IUploadPipelineBuilder AddScanner(
        Func<IServiceProvider, IUploadScanner> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
    {
        ArgumentNullException.ThrowIfNull(factory);
        FileTransferBuilder.ValidateLifetime(lifetime);
        _scannerDescriptors.Add(
            PipelineComponentDescriptor.FromFactory(
                provider => factory(provider)
                            ?? throw new InvalidOperationException(
                                $"The malware scanner factory for pipeline '{Name}' returned null."),
                lifetime));
        return this;
    }

    public IUploadPipelineBuilder AddScanner<TScanner>(ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TScanner : class, IUploadScanner
    {
        FileTransferBuilder.ValidateLifetime(lifetime);
        _scannerDescriptors.Add(PipelineComponentDescriptor.FromType(typeof(TScanner), lifetime));
        return this;
    }

    public IUploadPipelineBuilder UseScannerExecutionMode(UploadExecutionMode executionMode)
    {
        if (!Enum.IsDefined(executionMode))
        {
            throw new ArgumentOutOfRangeException(nameof(executionMode));
        }

        _scannerExecutionMode = executionMode;
        return this;
    }

    public IUploadPipelineBuilder UseParallelScanners(bool cancelOnFirstNonClean = false)
    {
        _scannerExecutionMode = UploadExecutionMode.Parallel;
        _cancelOnFirstNonClean = cancelOnFirstNonClean;
        return this;
    }

    public IUploadPipelineBuilder ConfigureCompositeScanner(CompositeUploadScannerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(options.ExecutionMode))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Unsupported execution mode.");
        }

        _scannerExecutionMode = options.ExecutionMode;
        _cancelOnFirstNonClean = options.CancelOnFirstNonClean;
        return this;
    }

    public UploadPipelineRegistration Commit(bool allowReplace)
    {
        if (_sharedStagingName is null && _stagingFactory is null)
        {
            throw new InvalidOperationException(
                $"Upload pipeline '{Name}' must configure staging via UseStaging(...).");
        }

        if (_mimePolicyFactory is null)
        {
            throw new InvalidOperationException(
                $"Upload pipeline '{Name}' must configure allowed MIME types via AllowMimeTypes(...) or UseMimePolicy(...).");
        }

        if (_detectorDescriptors.Count == 0)
        {
            throw new InvalidOperationException(
                $"Upload pipeline '{Name}' must configure at least one MIME detector via UseMimeDetector(...), AddMimeDetector(...), or a detector package extension (such as UseLibmagicMimeDetector(...), AddLibmagicMimeDetector(...), UseFileSignaturesMimeDetector(...), or UseManagedCodeMimeTypesMimeDetector(...)).");
        }

        if (_scannerDescriptors.Count == 0)
        {
            throw new InvalidOperationException(
                $"Upload pipeline '{Name}' must configure at least one malware scanner via UseScanner(...), AddScanner(...), UseFileScanScanner(...), AddFileScanScanner(...), UseFileScanEngine(...), or AddFileScanEngine(...).");
        }

        if (allowReplace)
        {
            FileTransferBuilder.RemoveKeyed(Services, typeof(UploadStaging), _componentKey);
            FileTransferBuilder.RemovePipelineComponents(Services, typeof(IUploadMimeDetector), Name);
            FileTransferBuilder.RemovePipelineComponents(Services, typeof(IUploadScanner), Name);
            FileTransferBuilder.RemoveKeyed(Services, typeof(UploadPipeline), Name);
        }

        var sharedStagingName = _sharedStagingName;
        if (_stagingFactory is { } stagingFactory)
        {
            Services.AddKeyedSingleton<UploadStaging>(
                _componentKey,
                (
                    provider,
                    _) => stagingFactory(provider));
        }

        var detectorLifetime = RegisterDetectors();
        var scannerLifetime = RegisterScanners();
        var pipelineLifetime = NarrowestLifetime(detectorLifetime, scannerLifetime);
        var mimePolicyFactory = _mimePolicyFactory;
        var requireExtensionMatchOverride = _requireExtensionMatchOverride;
        var componentKey = _componentKey;

        Services.Add(
            new ServiceDescriptor(
                typeof(UploadPipeline),
                Name,
                (
                    provider,
                    _) =>
                {
                    var staging = sharedStagingName is not null
                        ? provider.GetRequiredKeyedService<UploadStaging>(sharedStagingName)
                        : provider.GetRequiredKeyedService<UploadStaging>(componentKey);
                    var detector = provider.GetRequiredKeyedService<IUploadMimeDetector>(componentKey);
                    var scanner = provider.GetRequiredKeyedService<IUploadScanner>(componentKey);
                    var policyOptions = mimePolicyFactory(provider);
                    if (requireExtensionMatchOverride.HasValue)
                    {
                        policyOptions = new UploadMimePolicyOptions
                        {
                            AllowedMimeTypes = [.. policyOptions.AllowedMimeTypes],
                            RequireExtensionMatch = requireExtensionMatchOverride.Value,
                        };
                    }

                    var policy = new UploadMimePolicy(detector, policyOptions);
                    return new UploadPipeline(staging, policy, scanner);
                },
                pipelineLifetime));

        return new UploadPipelineRegistration(Name, sharedStagingName, pipelineLifetime);
    }

    private ServiceLifetime RegisterDetectors()
    {
        if (_detectorDescriptors.Count == 1)
        {
            var single = _detectorDescriptors[0];
            Services.Add(single.ToServiceDescriptor(typeof(IUploadMimeDetector), _componentKey));
            return single.Lifetime;
        }

        var itemKeys = new UploadPipelineComponentItemKey[_detectorDescriptors.Count];
        var narrowest = ServiceLifetime.Singleton;
        for (var i = 0; i < _detectorDescriptors.Count; i++)
        {
            itemKeys[i] = new UploadPipelineComponentItemKey(Name, i);
            Services.Add(_detectorDescriptors[i].ToServiceDescriptor(typeof(IUploadMimeDetector), itemKeys[i]));
            narrowest = NarrowestLifetime(narrowest, _detectorDescriptors[i].Lifetime);
        }

        var compositeOptions = new CompositeUploadMimeDetectorOptions
        {
            ExecutionMode = _detectorExecutionMode,
            Strategy = _detectorStrategy,
            NonSeekableInspectionBytes = _nonSeekableInspectionBytes,
        };

        Services.Add(
            new ServiceDescriptor(
                typeof(IUploadMimeDetector),
                _componentKey,
                (
                    provider,
                    _) =>
                {
                    var detectors = new IUploadMimeDetector[itemKeys.Length];
                    for (var i = 0; i < itemKeys.Length; i++)
                    {
                        detectors[i] = provider.GetRequiredKeyedService<IUploadMimeDetector>(itemKeys[i]);
                    }

                    return new CompositeUploadMimeDetector(detectors, compositeOptions);
                },
                narrowest));

        return narrowest;
    }

    private ServiceLifetime RegisterScanners()
    {
        if (_scannerDescriptors.Count == 1)
        {
            var single = _scannerDescriptors[0];
            Services.Add(single.ToServiceDescriptor(typeof(IUploadScanner), _componentKey));
            return single.Lifetime;
        }

        var itemKeys = new UploadPipelineComponentItemKey[_scannerDescriptors.Count];
        var narrowest = ServiceLifetime.Singleton;
        for (var i = 0; i < _scannerDescriptors.Count; i++)
        {
            itemKeys[i] = new UploadPipelineComponentItemKey(Name, i);
            Services.Add(_scannerDescriptors[i].ToServiceDescriptor(typeof(IUploadScanner), itemKeys[i]));
            narrowest = NarrowestLifetime(narrowest, _scannerDescriptors[i].Lifetime);
        }

        var compositeOptions = new CompositeUploadScannerOptions
        {
            ExecutionMode = _scannerExecutionMode,
            CancelOnFirstNonClean = _cancelOnFirstNonClean,
        };

        Services.Add(
            new ServiceDescriptor(
                typeof(IUploadScanner),
                _componentKey,
                (
                    provider,
                    _) =>
                {
                    var scanners = new IUploadScanner[itemKeys.Length];
                    for (var i = 0; i < itemKeys.Length; i++)
                    {
                        scanners[i] = provider.GetRequiredKeyedService<IUploadScanner>(itemKeys[i]);
                    }

                    return new CompositeUploadScanner(scanners, compositeOptions);
                },
                narrowest));

        return narrowest;
    }

    private static ServiceLifetime NarrowestLifetime(
        ServiceLifetime first,
        ServiceLifetime second)
    {
        if (first == ServiceLifetime.Transient || second == ServiceLifetime.Transient)
        {
            return ServiceLifetime.Transient;
        }

        if (first == ServiceLifetime.Scoped || second == ServiceLifetime.Scoped)
        {
            return ServiceLifetime.Scoped;
        }

        return ServiceLifetime.Singleton;
    }

    private readonly record struct PipelineComponentDescriptor(
        Func<IServiceProvider, object>? Factory,
        Type? ImplementationType,
        ServiceLifetime Lifetime)
    {
        public static PipelineComponentDescriptor FromFactory(
            Func<IServiceProvider, object> factory,
            ServiceLifetime lifetime) =>
            new(factory, null, lifetime);

        public static PipelineComponentDescriptor FromType(
            Type implementationType,
            ServiceLifetime lifetime) =>
            new(null, implementationType, lifetime);

        public ServiceDescriptor ToServiceDescriptor(
            Type serviceType,
            object serviceKey) =>
            Factory is { } factory
                ? new ServiceDescriptor(
                    serviceType,
                    serviceKey,
                    (
                        provider,
                        _) => factory(provider),
                    Lifetime)
                : new ServiceDescriptor(serviceType, serviceKey, ImplementationType!, Lifetime);
    }

    private sealed class ValidationMimeDetector : IUploadMimeDetector
    {
        public static ValidationMimeDetector Instance { get; } = new();

        public ValueTask<string?> DetectAsync(
            Stream source,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<string?>(null);
    }
}
