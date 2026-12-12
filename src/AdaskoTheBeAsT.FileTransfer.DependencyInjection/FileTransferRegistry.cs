using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection;

/// <summary>Describes a pipeline registered through <see cref="IFileTransferBuilder"/>.</summary>
public sealed record UploadPipelineRegistration(
    string Name,
    string? SharedStagingName,
    ServiceLifetime Lifetime);

/// <summary>Read-only view of named FileTransfer components registered through <see cref="IFileTransferBuilder"/>.</summary>
public interface IFileTransferRegistry
{
    /// <summary>Registered upload source names.</summary>
    IReadOnlySet<string> Sources { get; }

    /// <summary>Registered upload target names.</summary>
    IReadOnlySet<string> Targets { get; }

    /// <summary>Registered download-capable target names (includes upload targets and standalone download targets).</summary>
    IReadOnlySet<string> DownloadTargets { get; }

    /// <summary>Registered shared staging names.</summary>
    IReadOnlySet<string> Stagings { get; }

    /// <summary>Registered upload pipelines keyed by name.</summary>
    IReadOnlyDictionary<string, UploadPipelineRegistration> Pipelines { get; }

    /// <summary>Validates cross-component references (such as pipelines pointing to named shared staging).</summary>
    void Validate();

    /// <summary>Validates a single pipeline's cross-component references if it was registered via <see cref="IFileTransferBuilder"/>.</summary>
    void ValidatePipeline(string name);
}

/// <summary>Tracks named FileTransfer components registered on an <see cref="IServiceCollection"/> to detect duplicates and missing references early.</summary>
public sealed class FileTransferRegistry : IFileTransferRegistry
{
    private readonly HashSet<string> _sources = new(StringComparer.Ordinal);
    private readonly HashSet<string> _targets = new(StringComparer.Ordinal);
    private readonly HashSet<string> _downloadTargets = new(StringComparer.Ordinal);
    private readonly HashSet<string> _stagings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UploadPipelineRegistration> _pipelines = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<string>> _compositeUploadTargets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<string>> _compositeDownloadTargets = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public IReadOnlySet<string> Sources => _sources;

    /// <inheritdoc />
    public IReadOnlySet<string> Targets => _targets;

    /// <inheritdoc />
    public IReadOnlySet<string> DownloadTargets => _downloadTargets;

    /// <inheritdoc />
    public IReadOnlySet<string> Stagings => _stagings;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, UploadPipelineRegistration> Pipelines => _pipelines;

    /// <summary>Gets the shared <see cref="FileTransferRegistry"/> on <paramref name="services"/> or creates and registers one.</summary>
    public static FileTransferRegistry GetOrAdd(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        for (var i = 0; i < services.Count; i++)
        {
            if (services[i].ServiceType == typeof(FileTransferRegistry)
                && !services[i].IsKeyedService
                && services[i].ImplementationInstance is FileTransferRegistry existing)
            {
                return existing;
            }
        }

        var created = new FileTransferRegistry();
        services.AddSingleton(created);
        services.AddSingleton<IFileTransferRegistry>(created);
        return created;
    }

    /// <summary>Records a named upload source, throwing if that name is already registered.</summary>
    public void RegisterSource(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!_sources.Add(name))
        {
            throw new InvalidOperationException($"An upload source named '{name}' is already registered.");
        }
    }

    /// <summary>Records or replaces a named upload source.</summary>
    public void ReplaceSource(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _sources.Add(name);
    }

    /// <summary>Records a named upload target, throwing if that name is already registered.</summary>
    public void RegisterTarget(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!_targets.Add(name))
        {
            throw new InvalidOperationException($"An upload target named '{name}' is already registered.");
        }
    }

    /// <summary>Records or replaces a named upload target.</summary>
    public void ReplaceTarget(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _targets.Add(name);
    }

    /// <summary>Records a named download target, throwing if that name is already registered.</summary>
    public void RegisterDownloadTarget(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!_downloadTargets.Add(name))
        {
            throw new InvalidOperationException($"A download target named '{name}' is already registered.");
        }
    }

    /// <summary>Records or replaces a named download target.</summary>
    public void ReplaceDownloadTarget(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _downloadTargets.Add(name);
    }

    /// <summary>Records a named shared staging registration, throwing if that name is already registered.</summary>
    public void RegisterStaging(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!_stagings.Add(name))
        {
            throw new InvalidOperationException($"An upload staging named '{name}' is already registered.");
        }
    }

    /// <summary>Records or replaces a named shared staging registration.</summary>
    public void ReplaceStaging(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _stagings.Add(name);
    }

    /// <summary>Ensures a pipeline with <paramref name="name"/> has not already been registered.</summary>
    public void EnsurePipelineNotRegistered(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (_pipelines.ContainsKey(name))
        {
            throw new InvalidOperationException($"An upload pipeline named '{name}' is already registered.");
        }
    }

    /// <summary>Records a completed pipeline registration.</summary>
    public void RecordPipeline(
        UploadPipelineRegistration registration,
        bool allowReplace)
    {
        ArgumentNullException.ThrowIfNull(registration);
        if (!allowReplace)
        {
            EnsurePipelineNotRegistered(registration.Name);
        }

        _pipelines[registration.Name] = registration;
    }

    /// <summary>Records named upload targets referenced by a composite upload target for cross-reference validation.</summary>
    public void RecordCompositeUploadTarget(
        string name,
        IReadOnlyList<string> referencedTargets)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(referencedTargets);
        _compositeUploadTargets[name] = [.. referencedTargets];
    }

    /// <summary>Removes composite upload target reference metadata when a target is replaced.</summary>
    public void RemoveCompositeUploadTarget(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _compositeUploadTargets.Remove(name);
    }

    /// <summary>Records named download targets referenced by a composite download target for cross-reference validation.</summary>
    public void RecordCompositeDownloadTarget(
        string name,
        IReadOnlyList<string> referencedTargets)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(referencedTargets);
        _compositeDownloadTargets[name] = [.. referencedTargets];
    }

    /// <summary>Removes composite download target reference metadata when a target is replaced or switched to upload-only.</summary>
    public void RemoveCompositeDownloadTarget(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _compositeDownloadTargets.Remove(name);
    }

    /// <summary>Removes a named download target record when switching a composite target to upload-only.</summary>
    public void UnregisterDownloadTarget(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _downloadTargets.Remove(name);
        _compositeDownloadTargets.Remove(name);
    }

    /// <inheritdoc />
    public void Validate()
    {
        foreach (var pipeline in _pipelines.Values)
        {
            ValidatePipelineRegistration(pipeline);
        }

        foreach (var (compositeName, refs) in _compositeUploadTargets)
        {
            foreach (var referenced in refs)
            {
                if (!_targets.Contains(referenced))
                {
                    throw new InvalidOperationException(
                        $"Composite upload target '{compositeName}' references upload target '{referenced}', but no upload target is registered with that name.");
                }
            }
        }

        foreach (var (compositeName, refs) in _compositeDownloadTargets)
        {
            foreach (var referenced in refs)
            {
                if (!_downloadTargets.Contains(referenced))
                {
                    throw new InvalidOperationException(
                        $"Composite download target '{compositeName}' references download target '{referenced}', but no download target is registered with that name.");
                }
            }
        }
    }

    /// <inheritdoc />
    public void ValidatePipeline(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (_pipelines.TryGetValue(name, out var registration))
        {
            ValidatePipelineRegistration(registration);
        }
    }

    private void ValidatePipelineRegistration(UploadPipelineRegistration registration)
    {
        if (registration.SharedStagingName is { } stagingName && !_stagings.Contains(stagingName))
        {
            throw new InvalidOperationException(
                $"Upload pipeline '{registration.Name}' references staging '{stagingName}', but no upload staging is registered with that name.");
        }
    }
}
