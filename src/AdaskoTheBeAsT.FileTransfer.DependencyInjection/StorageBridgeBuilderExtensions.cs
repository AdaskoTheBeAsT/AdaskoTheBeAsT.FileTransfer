using AdaskoTheBeAsT.Storage.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection;

/// <summary>
/// Generic Layer 0 storage bridge extensions connecting any <c>AdaskoTheBeAsT.Storage.*</c> backend
/// (<see cref="IWriteStorage"/> / <see cref="IReadStorage"/> / <see cref="IStorageStoreResolver"/>)
/// to named FileTransfer upload and download targets.
/// </summary>
public static class StorageBridgeBuilderExtensions
{
    /// <summary>
    /// Registers a Layer 0 <see cref="IStorageStore"/> instance under <paramref name="name"/> for upload
    /// (when implementing <see cref="IWriteStorage"/>) and/or download (when implementing <see cref="IReadStorage"/>).
    /// </summary>
    public static IFileTransferBuilder AddStorageTarget(
        this IFileTransferBuilder builder,
        string name,
        IStorageStore store,
        bool enforceHexGuidKey = true)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(store);

        var registered = false;
        if (store is IWriteStorage writeStorage)
        {
            builder.AddTarget(name, _ => new StorageUploadAdapter(writeStorage, enforceHexGuidKey));
            registered = true;
        }

        if (store is IReadStorage readStorage)
        {
            builder.AddDownloadTarget(name, _ => new StorageDownloadAdapter(readStorage));
            registered = true;
        }

        if (!registered)
        {
            throw new ArgumentException(
                $"Storage store '{store.StoreName}' implements neither IWriteStorage nor IReadStorage.",
                nameof(store));
        }

        return builder;
    }

    /// <summary>
    /// Registers a bidirectional Layer 0 storage backend factory under <paramref name="name"/> for both uploads and downloads.
    /// </summary>
    public static IFileTransferBuilder AddStorageTarget<TStorage>(
        this IFileTransferBuilder builder,
        string name,
        Func<IServiceProvider, TStorage> factory,
        bool enforceHexGuidKey = true,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TStorage : class, IWriteStorage, IReadStorage
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);

        var instanceKey = new StorageBridgeInstanceKey(name);
        builder.Services.Add(
            new ServiceDescriptor(
                typeof(TStorage),
                instanceKey,
                (
                        provider,
                        _) => factory(provider)
                              ?? throw new InvalidOperationException(
                                  $"The storage factory for target '{name}' returned null."),
                lifetime));

        builder.AddTarget(
            name,
            provider => new StorageUploadAdapter(
                provider.GetRequiredKeyedService<TStorage>(instanceKey),
                enforceHexGuidKey),
            lifetime);

        builder.AddDownloadTarget(
            name,
            provider => new StorageDownloadAdapter(provider.GetRequiredKeyedService<TStorage>(instanceKey)),
            lifetime);

        return builder;
    }

    /// <summary>Registers a write-only Layer 0 <see cref="IWriteStorage"/> target under <paramref name="name"/>.</summary>
    public static IFileTransferBuilder AddStorageWriteTarget(
        this IFileTransferBuilder builder,
        string name,
        Func<IServiceProvider, IWriteStorage> factory,
        bool enforceHexGuidKey = true,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);

        return builder.AddTarget(
            name,
            provider => new StorageUploadAdapter(
                factory(provider) ??
                throw new InvalidOperationException($"The write storage factory for target '{name}' returned null."),
                enforceHexGuidKey),
            lifetime);
    }

    /// <summary>Registers a read-only Layer 0 <see cref="IReadStorage"/> download target under <paramref name="name"/>.</summary>
    public static IFileTransferBuilder AddStorageReadTarget(
        this IFileTransferBuilder builder,
        string name,
        Func<IServiceProvider, IReadStorage> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);

        return builder.AddDownloadTarget(
            name,
            provider => new StorageDownloadAdapter(
                factory(provider) ??
                throw new InvalidOperationException($"The read storage factory for target '{name}' returned null.")),
            lifetime);
    }

    /// <summary>
    /// Bridges a named store registered in <see cref="IStorageStoreResolver"/> into FileTransfer as both
    /// an upload target and a download target.
    /// </summary>
    public static IFileTransferBuilder AddNamedStorageTarget(
        this IFileTransferBuilder builder,
        string targetName,
        string? storeName = null,
        bool enforceHexGuidKey = true,
        bool enableUpload = true,
        bool enableDownload = true)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetName);
        if (!enableUpload && !enableDownload)
        {
            throw new ArgumentException("Enable at least one of upload or download.", nameof(enableUpload));
        }

        var resolvedStoreName = string.IsNullOrWhiteSpace(storeName) ? targetName : storeName;

        if (enableUpload)
        {
            builder.AddTarget(
                targetName,
                provider => new StorageUploadAdapter(
                    provider.GetRequiredService<IStorageStoreResolver>().ResolveWrite(resolvedStoreName),
                    enforceHexGuidKey));
        }

        if (enableDownload)
        {
            builder.AddDownloadTarget(
                targetName,
                provider => new StorageDownloadAdapter(
                    provider.GetRequiredService<IStorageStoreResolver>().ResolveRead(resolvedStoreName)));
        }

        return builder;
    }

    private sealed record StorageBridgeInstanceKey(string TargetName);
}
