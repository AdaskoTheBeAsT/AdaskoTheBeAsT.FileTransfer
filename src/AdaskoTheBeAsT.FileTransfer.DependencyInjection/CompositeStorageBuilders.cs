using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection;

internal sealed record CompositeStorageMemberKey(
    string CompositeName,
    string MemberName);

internal sealed class CompositeUploadTargetBuilder(
    string name,
    IServiceCollection services) : ICompositeUploadTargetBuilder
{
    private readonly List<MemberUploadEntry> _entries = [];
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private bool _hasPrimary;
    private UploadExecutionMode _executionMode = UploadExecutionMode.Sequential;
    private UploadStorageWritePolicy _writePolicy = UploadStorageWritePolicy.AllMustSucceed;
    private int? _minimumSucceededTargets;
    private TimeSpan _rollbackTimeout = TimeSpan.FromSeconds(15);
    private Action<StorageTargetFailure>? _onTargetFailure;

    public string Name { get; } = name;
    public IServiceCollection Services { get; } = services;

    public ICompositeUploadTargetBuilder AddTarget(
        string targetName,
        bool isPrimary = false)
    {
        ValidateMemberName(targetName, isPrimary);
        _entries.Add(MemberUploadEntry.Reference(targetName, isPrimary));
        return this;
    }

    public ICompositeUploadTargetBuilder AddTarget(
        string targetName,
        Func<IServiceProvider, IUploadStorage> factory,
        bool isPrimary = false,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
    {
        ArgumentNullException.ThrowIfNull(factory);
        FileTransferBuilder.ValidateLifetime(lifetime);
        ValidateMemberName(targetName, isPrimary);
        _entries.Add(MemberUploadEntry.FromFactory(targetName, factory, isPrimary, lifetime));
        return this;
    }

    public ICompositeUploadTargetBuilder AddTarget<TStorage>(
        string targetName,
        bool isPrimary = false,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TStorage : class, IUploadStorage
    {
        FileTransferBuilder.ValidateLifetime(lifetime);
        ValidateMemberName(targetName, isPrimary);
        _entries.Add(MemberUploadEntry.FromType(targetName, typeof(TStorage), isPrimary, lifetime));
        return this;
    }

    public ICompositeUploadTargetBuilder UseExecutionMode(UploadExecutionMode executionMode)
    {
        if (!Enum.IsDefined(executionMode))
        {
            throw new ArgumentOutOfRangeException(nameof(executionMode));
        }

        _executionMode = executionMode;
        return this;
    }

    public ICompositeUploadTargetBuilder UseParallelExecution() =>
        UseExecutionMode(UploadExecutionMode.Parallel);

    public ICompositeUploadTargetBuilder UseWritePolicy(UploadStorageWritePolicy writePolicy)
    {
        if (!Enum.IsDefined(writePolicy))
        {
            throw new ArgumentOutOfRangeException(nameof(writePolicy));
        }

        _writePolicy = writePolicy;
        return this;
    }

    public ICompositeUploadTargetBuilder UseAllMustSucceed() =>
        UseWritePolicy(UploadStorageWritePolicy.AllMustSucceed);

    public ICompositeUploadTargetBuilder UsePrimaryRequired() =>
        UseWritePolicy(UploadStorageWritePolicy.PrimaryRequired);

    public ICompositeUploadTargetBuilder UseQuorum(int? minimumSucceededTargets = null)
    {
        if (minimumSucceededTargets.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minimumSucceededTargets.Value);
        }

        _writePolicy = UploadStorageWritePolicy.Quorum;
        _minimumSucceededTargets = minimumSucceededTargets;
        return this;
    }

    public ICompositeUploadTargetBuilder WithRollbackTimeout(TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "RollbackTimeout must be positive.");
        }

        _rollbackTimeout = timeout;
        return this;
    }

    public ICompositeUploadTargetBuilder OnTargetFailure(Action<StorageTargetFailure> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        _onTargetFailure = callback;
        return this;
    }

    public ICompositeUploadTargetBuilder ConfigureOptions(CompositeUploadStorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(options.ExecutionMode))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Unsupported execution mode.");
        }

        if (!Enum.IsDefined(options.WritePolicy))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Unsupported write policy.");
        }

        if (options.RollbackTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "RollbackTimeout must be positive.");
        }

        if (options.MinimumSucceededTargets.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MinimumSucceededTargets.Value);
        }

        _executionMode = options.ExecutionMode;
        _writePolicy = options.WritePolicy;
        _minimumSucceededTargets = options.MinimumSucceededTargets;
        _rollbackTimeout = options.RollbackTimeout;
        _onTargetFailure = options.OnTargetFailure;
        return this;
    }

    public IReadOnlyList<string> Commit(
        FileTransferRegistry registry,
        bool allowReplace)
    {
        if (_entries.Count == 0)
        {
            throw new InvalidOperationException(
                $"Composite upload target '{Name}' must configure at least one storage target via AddTarget(...).");
        }

        var options = new CompositeUploadStorageOptions
        {
            ExecutionMode = _executionMode,
            WritePolicy = _writePolicy,
            MinimumSucceededTargets = _minimumSucceededTargets,
            RollbackTimeout = _rollbackTimeout,
            OnTargetFailure = _onTargetFailure,
        };

        // Eagerly validate option combinations (such as Quorum bounds).
        ValidateUploadOptions(options, _entries.Count);

        if (allowReplace)
        {
            FileTransferBuilder.RemoveKeyed(Services, typeof(IUploadStorage), Name);
            FileTransferBuilder.RemoveCompositeMembers(Services, typeof(IUploadStorage), Name);
            registry.ReplaceTarget(Name);
            registry.RemoveCompositeUploadTarget(Name);
        }
        else
        {
            registry.RegisterTarget(Name);
        }

        var referencedNames = new List<string>();
        var bindings = new (string TargetName, object ServiceKey, bool IsPrimary)[_entries.Count];
        var narrowest = ServiceLifetime.Singleton;

        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            if (entry.IsReference)
            {
                referencedNames.Add(entry.Name);
                bindings[i] = (entry.Name, entry.Name, entry.IsPrimary);
                narrowest = FileTransferBuilder.NarrowestLifetime(
                    narrowest,
                    FileTransferBuilder.FindKeyedLifetime(Services, typeof(IUploadStorage), entry.Name));
            }
            else
            {
                var memberKey = new CompositeStorageMemberKey(Name, entry.Name);
                Services.Add(entry.ToServiceDescriptor(memberKey, Name));
                bindings[i] = (entry.Name, memberKey, entry.IsPrimary);
                narrowest = FileTransferBuilder.NarrowestLifetime(narrowest, entry.Lifetime);
            }
        }

        Services.Add(
            new ServiceDescriptor(
                typeof(IUploadStorage),
                Name,
                (
                    provider,
                    _) =>
                {
                    var targets = new UploadStorageTarget[bindings.Length];
                    for (var i = 0; i < bindings.Length; i++)
                    {
                        var storage = provider.GetRequiredKeyedService<IUploadStorage>(bindings[i].ServiceKey);
                        targets[i] = new UploadStorageTarget(bindings[i].TargetName, storage, bindings[i].IsPrimary);
                    }

                    return new CompositeUploadStorage(targets, options);
                },
                narrowest));

        if (referencedNames.Count > 0)
        {
            registry.RecordCompositeUploadTarget(Name, referencedNames);
        }

        return referencedNames;
    }

    internal static void ValidateUploadOptions(
        CompositeUploadStorageOptions options,
        int targetCount)
    {
        if (options.MinimumSucceededTargets.HasValue && options.MinimumSucceededTargets.Value > targetCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"MinimumSucceededTargets ({options.MinimumSucceededTargets.Value}) cannot exceed the configured target count ({targetCount}).");
        }
    }

    private void ValidateMemberName(
        string targetName,
        bool isPrimary)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetName);
        if (string.Equals(targetName, Name, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Composite upload target '{Name}' cannot reference itself.");
        }

        if (!_names.Add(targetName))
        {
            throw new InvalidOperationException(
                $"Composite upload target '{Name}' already contains a member named '{targetName}'.");
        }

        if (isPrimary)
        {
            if (_hasPrimary)
            {
                throw new InvalidOperationException(
                    $"Composite upload target '{Name}' can mark at most one member target as primary.");
            }

            _hasPrimary = true;
        }
    }

    private readonly record struct MemberUploadEntry(
        string Name,
        bool IsReference,
        bool IsPrimary,
        Func<IServiceProvider, IUploadStorage>? Factory,
        Type? ImplementationType,
        ServiceLifetime Lifetime)
    {
        public static MemberUploadEntry Reference(
            string name,
            bool isPrimary) =>
            new(name, true, isPrimary, null, null, ServiceLifetime.Singleton);

        public static MemberUploadEntry FromFactory(
            string name,
            Func<IServiceProvider, IUploadStorage> factory,
            bool isPrimary,
            ServiceLifetime lifetime) =>
            new(name, false, isPrimary, factory, null, lifetime);

        public static MemberUploadEntry FromType(
            string name,
            Type implementationType,
            bool isPrimary,
            ServiceLifetime lifetime) =>
            new(name, false, isPrimary, null, implementationType, lifetime);

        public ServiceDescriptor ToServiceDescriptor(
            CompositeStorageMemberKey key,
            string compositeName)
        {
            if (Factory is { } factory)
            {
                var memberName = Name;
                return new ServiceDescriptor(
                    typeof(IUploadStorage),
                    key,
                    (
                            provider,
                            _) => factory(provider)
                                  ?? throw new InvalidOperationException(
                                      $"The upload target factory for '{memberName}' in composite '{compositeName}' returned null."),
                    Lifetime);
            }

            return new ServiceDescriptor(typeof(IUploadStorage), key, ImplementationType!, Lifetime);
        }
    }
}

internal sealed class CompositeDownloadFailoverOptionsState : ICompositeDownloadFailoverOptionsBuilder
{
    public HashSet<DownloadError> FailoverErrors { get; private set; } =
        [.. CompositeDownloadStorageOptions.DefaultFailoverErrors];

    public bool FailoverOnUnexpected { get; private set; } = true;
    public Action<DownloadTargetFailover>? OnFailoverCallback { get; private set; }

    public ICompositeDownloadFailoverOptionsBuilder FailoverOn(params DownloadError[] errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        foreach (var error in errors)
        {
            if (!Enum.IsDefined(error))
            {
                throw new ArgumentOutOfRangeException(nameof(errors), "Unsupported download error.");
            }
        }

        FailoverErrors = [.. errors];
        return this;
    }

    public ICompositeDownloadFailoverOptionsBuilder FailoverOnUnexpectedException(bool enabled = true)
    {
        FailoverOnUnexpected = enabled;
        return this;
    }

    public ICompositeDownloadFailoverOptionsBuilder OnFailover(Action<DownloadTargetFailover> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        OnFailoverCallback = callback;
        return this;
    }

    public ICompositeDownloadFailoverOptionsBuilder ConfigureOptions(CompositeDownloadStorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.FailoverErrors);
        foreach (var error in options.FailoverErrors)
        {
            if (!Enum.IsDefined(error))
            {
                throw new ArgumentOutOfRangeException(nameof(options), "Unsupported download error in FailoverErrors.");
            }
        }

        FailoverErrors = [.. options.FailoverErrors];
        FailoverOnUnexpected = options.FailoverOnUnexpectedException;
        OnFailoverCallback = options.OnFailover;
        return this;
    }

    public CompositeDownloadStorageOptions BuildOptions() => new()
    {
        FailoverErrors = new HashSet<DownloadError>(FailoverErrors),
        FailoverOnUnexpectedException = FailoverOnUnexpected,
        OnFailover = OnFailoverCallback,
    };
}

internal sealed class CompositeDownloadTargetBuilder(
    string name,
    IServiceCollection services) : ICompositeDownloadTargetBuilder
{
    private readonly List<MemberDownloadEntry> _entries = [];
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly CompositeDownloadFailoverOptionsState _options = new();

    public string Name { get; } = name;
    public IServiceCollection Services { get; } = services;

    public ICompositeDownloadTargetBuilder AddTarget(string targetName)
    {
        ValidateMemberName(targetName);
        _entries.Add(MemberDownloadEntry.Reference(targetName));
        return this;
    }

    public ICompositeDownloadTargetBuilder AddTarget(
        string targetName,
        Func<IServiceProvider, IDownloadStorage> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
    {
        ArgumentNullException.ThrowIfNull(factory);
        FileTransferBuilder.ValidateLifetime(lifetime);
        ValidateMemberName(targetName);
        _entries.Add(MemberDownloadEntry.FromFactory(targetName, factory, lifetime));
        return this;
    }

    public ICompositeDownloadTargetBuilder AddTarget<TStorage>(
        string targetName,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TStorage : class, IDownloadStorage
    {
        FileTransferBuilder.ValidateLifetime(lifetime);
        ValidateMemberName(targetName);
        _entries.Add(MemberDownloadEntry.FromType(targetName, typeof(TStorage), lifetime));
        return this;
    }

    public ICompositeDownloadFailoverOptionsBuilder FailoverOn(params DownloadError[] errors) =>
        _options.FailoverOn(errors);

    public ICompositeDownloadFailoverOptionsBuilder FailoverOnUnexpectedException(bool enabled = true) =>
        _options.FailoverOnUnexpectedException(enabled);

    public ICompositeDownloadFailoverOptionsBuilder OnFailover(Action<DownloadTargetFailover> callback) =>
        _options.OnFailover(callback);

    public ICompositeDownloadFailoverOptionsBuilder ConfigureOptions(CompositeDownloadStorageOptions options) =>
        _options.ConfigureOptions(options);

    public IReadOnlyList<string> Commit(
        FileTransferRegistry registry,
        bool allowReplace)
    {
        if (_entries.Count == 0)
        {
            throw new InvalidOperationException(
                $"Composite download target '{Name}' must configure at least one download target via AddTarget(...).");
        }

        var options = _options.BuildOptions();

        if (allowReplace)
        {
            FileTransferBuilder.RemoveKeyed(Services, typeof(IDownloadStorage), Name);
            FileTransferBuilder.RemoveCompositeMembers(Services, typeof(IDownloadStorage), Name);
            registry.ReplaceDownloadTarget(Name);
            registry.RemoveCompositeDownloadTarget(Name);
        }
        else
        {
            registry.RegisterDownloadTarget(Name);
        }

        var referencedNames = new List<string>();
        var bindings = new (string TargetName, object ServiceKey)[_entries.Count];
        var narrowest = ServiceLifetime.Singleton;

        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            if (entry.IsReference)
            {
                referencedNames.Add(entry.Name);
                bindings[i] = (entry.Name, entry.Name);
                narrowest = FileTransferBuilder.NarrowestLifetime(
                    narrowest,
                    FileTransferBuilder.FindKeyedLifetime(Services, typeof(IDownloadStorage), entry.Name));
            }
            else
            {
                var memberKey = new CompositeStorageMemberKey(Name, entry.Name);
                Services.Add(entry.ToServiceDescriptor(memberKey, Name));
                bindings[i] = (entry.Name, memberKey);
                narrowest = FileTransferBuilder.NarrowestLifetime(narrowest, entry.Lifetime);
            }
        }

        Services.Add(
            new ServiceDescriptor(
                typeof(IDownloadStorage),
                Name,
                (
                    provider,
                    _) =>
                {
                    var targets = new DownloadStorageTarget[bindings.Length];
                    for (var i = 0; i < bindings.Length; i++)
                    {
                        var storage = provider.GetRequiredKeyedService<IDownloadStorage>(bindings[i].ServiceKey);
                        targets[i] = new DownloadStorageTarget(bindings[i].TargetName, storage);
                    }

                    return new CompositeDownloadStorage(targets, options);
                },
                narrowest));

        if (referencedNames.Count > 0)
        {
            registry.RecordCompositeDownloadTarget(Name, referencedNames);
        }

        return referencedNames;
    }

    private void ValidateMemberName(string targetName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetName);
        if (string.Equals(targetName, Name, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Composite download target '{Name}' cannot reference itself.");
        }

        if (!_names.Add(targetName))
        {
            throw new InvalidOperationException(
                $"Composite download target '{Name}' already contains a member named '{targetName}'.");
        }
    }

    private readonly record struct MemberDownloadEntry(
        string Name,
        bool IsReference,
        Func<IServiceProvider, IDownloadStorage>? Factory,
        Type? ImplementationType,
        ServiceLifetime Lifetime)
    {
        public static MemberDownloadEntry Reference(string name) =>
            new(name, true, null, null, ServiceLifetime.Singleton);

        public static MemberDownloadEntry FromFactory(
            string name,
            Func<IServiceProvider, IDownloadStorage> factory,
            ServiceLifetime lifetime) =>
            new(name, false, factory, null, lifetime);

        public static MemberDownloadEntry FromType(
            string name,
            Type implementationType,
            ServiceLifetime lifetime) =>
            new(name, false, null, implementationType, lifetime);

        public ServiceDescriptor ToServiceDescriptor(
            CompositeStorageMemberKey key,
            string compositeName)
        {
            if (Factory is { } factory)
            {
                var memberName = Name;
                return new ServiceDescriptor(
                    typeof(IDownloadStorage),
                    key,
                    (
                            provider,
                            _) => factory(provider)
                                  ?? throw new InvalidOperationException(
                                      $"The download target factory for '{memberName}' in composite '{compositeName}' returned null."),
                    Lifetime);
            }

            return new ServiceDescriptor(typeof(IDownloadStorage), key, ImplementationType!, Lifetime);
        }
    }
}

internal sealed class CompositeTargetBuilder(
    string name,
    IServiceCollection services) : ICompositeTargetBuilder
{
    private readonly CompositeUploadTargetBuilder _uploadBuilder = new(name, services);
    private readonly CompositeDownloadTargetBuilder _downloadBuilder = new(name, services);
    private CompositeStorageMode _mode = CompositeStorageMode.UploadAndFailoverDownload;
    private int _downloadTargetCount;

    public string Name { get; } = name;
    public IServiceCollection Services { get; } = services;

    public ICompositeTargetBuilder UseMode(CompositeStorageMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        _mode = mode;
        return this;
    }

    public ICompositeTargetBuilder UseUploadOnly() =>
        UseMode(CompositeStorageMode.UploadOnly);

    public ICompositeTargetBuilder EnableFailoverDownload() =>
        UseMode(CompositeStorageMode.UploadAndFailoverDownload);

    public ICompositeTargetBuilder AddTarget(
        string targetName,
        bool isPrimary = false)
    {
        _uploadBuilder.AddTarget(targetName, isPrimary);
        _downloadBuilder.AddTarget(targetName);
        _downloadTargetCount++;
        return this;
    }

    public ICompositeTargetBuilder AddUploadOnlyTarget(
        string targetName,
        bool isPrimary = false)
    {
        _uploadBuilder.AddTarget(targetName, isPrimary);
        return this;
    }

    public ICompositeTargetBuilder AddTarget(
        string targetName,
        Func<IServiceProvider, IUploadStorage> uploadFactory,
        Func<IServiceProvider, IDownloadStorage>? downloadFactory = null,
        bool isPrimary = false,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
    {
        _uploadBuilder.AddTarget(targetName, uploadFactory, isPrimary, lifetime);
        if (downloadFactory is not null)
        {
            _downloadBuilder.AddTarget(targetName, downloadFactory, lifetime);
            _downloadTargetCount++;
        }

        return this;
    }

    public ICompositeTargetBuilder AddTarget<TUploadStorage, TDownloadStorage>(
        string targetName,
        bool isPrimary = false,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TUploadStorage : class, IUploadStorage
        where TDownloadStorage : class, IDownloadStorage
    {
        _uploadBuilder.AddTarget<TUploadStorage>(targetName, isPrimary, lifetime);
        _downloadBuilder.AddTarget<TDownloadStorage>(targetName, lifetime);
        _downloadTargetCount++;
        return this;
    }

    public ICompositeTargetBuilder AddUploadOnlyTarget<TUploadStorage>(
        string targetName,
        bool isPrimary = false,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TUploadStorage : class, IUploadStorage
    {
        _uploadBuilder.AddTarget<TUploadStorage>(targetName, isPrimary, lifetime);
        return this;
    }

    public ICompositeTargetBuilder UseExecutionMode(UploadExecutionMode executionMode)
    {
        _uploadBuilder.UseExecutionMode(executionMode);
        return this;
    }

    public ICompositeTargetBuilder UseParallelExecution()
    {
        _uploadBuilder.UseParallelExecution();
        return this;
    }

    public ICompositeTargetBuilder UseWritePolicy(UploadStorageWritePolicy writePolicy)
    {
        _uploadBuilder.UseWritePolicy(writePolicy);
        return this;
    }

    public ICompositeTargetBuilder UseAllMustSucceed()
    {
        _uploadBuilder.UseAllMustSucceed();
        return this;
    }

    public ICompositeTargetBuilder UsePrimaryRequired()
    {
        _uploadBuilder.UsePrimaryRequired();
        return this;
    }

    public ICompositeTargetBuilder UseQuorum(int? minimumSucceededTargets = null)
    {
        _uploadBuilder.UseQuorum(minimumSucceededTargets);
        return this;
    }

    public ICompositeTargetBuilder WithRollbackTimeout(TimeSpan timeout)
    {
        _uploadBuilder.WithRollbackTimeout(timeout);
        return this;
    }

    public ICompositeTargetBuilder OnTargetFailure(Action<StorageTargetFailure> callback)
    {
        _uploadBuilder.OnTargetFailure(callback);
        return this;
    }

    public ICompositeTargetBuilder ConfigureUploadOptions(CompositeUploadStorageOptions options)
    {
        _uploadBuilder.ConfigureOptions(options);
        return this;
    }

    public ICompositeTargetBuilder ConfigureDownloadFailover(Action<ICompositeDownloadFailoverOptionsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _mode = CompositeStorageMode.UploadAndFailoverDownload;
        configure(_downloadBuilder);
        return this;
    }

    public ICompositeTargetBuilder ConfigureDownloadOptions(CompositeDownloadStorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _mode = CompositeStorageMode.UploadAndFailoverDownload;
        _downloadBuilder.ConfigureOptions(options);
        return this;
    }

    public void Commit(
        FileTransferRegistry registry,
        bool allowReplace)
    {
        if (_mode == CompositeStorageMode.UploadAndFailoverDownload && _downloadTargetCount == 0)
        {
            throw new InvalidOperationException(
                $"Composite target '{Name}' has failover download enabled, but no download-capable targets were added. Add download-capable targets via AddTarget(...) or switch to upload-only mode via UseUploadOnly().");
        }

        _uploadBuilder.Commit(registry, allowReplace);

        if (_mode == CompositeStorageMode.UploadAndFailoverDownload)
        {
            _downloadBuilder.Commit(registry, allowReplace);
        }
        else if (allowReplace)
        {
            FileTransferBuilder.RemoveKeyed(Services, typeof(IDownloadStorage), Name);
            FileTransferBuilder.RemoveCompositeMembers(Services, typeof(IDownloadStorage), Name);
            registry.UnregisterDownloadTarget(Name);
        }
    }
}
