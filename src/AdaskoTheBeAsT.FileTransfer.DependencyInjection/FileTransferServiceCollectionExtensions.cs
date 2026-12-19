using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection;

public static class FileTransferServiceCollectionExtensions
{
    /// <summary>
    /// Begins configuring named staging directories, validation pipelines, upload sources, and storage targets.
    /// Calling this method multiple times on the same <see cref="IServiceCollection"/> shares the same registry.
    /// </summary>
    public static IFileTransferBuilder AddFileTransfer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IUploadProgressNotifier, CompositeUploadProgressNotifier>();
        var registry = FileTransferRegistry.GetOrAdd(services);
        return new FileTransferBuilder(services, registry);
    }

    /// <summary>Registers a pluggable <see cref="IUploadProgressTransport"/> resolved by type.</summary>
    public static IServiceCollection AddUploadProgressTransport<TTransport>(this IServiceCollection services)
        where TTransport : class, IUploadProgressTransport
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IUploadProgressNotifier, CompositeUploadProgressNotifier>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IUploadProgressTransport, TTransport>());
        return services;
    }

    /// <summary>Registers a pluggable <see cref="IUploadProgressTransport"/> using a factory.</summary>
    public static IServiceCollection AddUploadProgressTransport(
        this IServiceCollection services,
        Func<IServiceProvider, IUploadProgressTransport> factory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(factory);
        services.TryAddSingleton<IUploadProgressNotifier, CompositeUploadProgressNotifier>();
        services.AddSingleton<IUploadProgressTransport>(provider => factory(provider)
                                                                    ?? throw new InvalidOperationException(
                                                                        "The upload progress transport factory returned null."));
        return services;
    }

    /// <summary>Registers a pluggable <see cref="IUploadProgressTransport"/> resolved by type.</summary>
    public static IFileTransferBuilder AddUploadProgressTransport<TTransport>(this IFileTransferBuilder builder)
        where TTransport : class, IUploadProgressTransport
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddUploadProgressTransport<TTransport>();
        return builder;
    }

    /// <summary>Registers a pluggable <see cref="IUploadProgressTransport"/> using a factory.</summary>
    public static IFileTransferBuilder AddUploadProgressTransport(
        this IFileTransferBuilder builder,
        Func<IServiceProvider, IUploadProgressTransport> factory)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddUploadProgressTransport(factory);
        return builder;
    }

    /// <summary>Configures named staging directories, validation pipelines, upload sources, and storage targets via a fluent builder.</summary>
    public static IServiceCollection AddFileTransfer(
        this IServiceCollection services,
        Action<IFileTransferBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        configure(services.AddFileTransfer());
        return services;
    }

    /// <summary>Registers local disk as a named upload-only target (<see cref="IUploadStorage"/>).</summary>
    public static IFileTransferBuilder AddDirectoryUploadTarget(
        this IFileTransferBuilder builder,
        string name,
        string directory)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        return builder.AddTarget(name, _ => new DirectoryUploadStorage(directory));
    }

    /// <summary>Registers local disk as a named upload-only target (<see cref="IUploadStorage"/>) resolved from <see cref="IServiceProvider"/>.</summary>
    public static IFileTransferBuilder AddDirectoryUploadTarget(
        this IFileTransferBuilder builder,
        string name,
        Func<IServiceProvider, string> directoryFactory)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(directoryFactory);
        return builder.AddTarget(
            name,
            provider =>
            {
                var directory = directoryFactory(provider);
                ArgumentException.ThrowIfNullOrWhiteSpace(directory);
                return new DirectoryUploadStorage(directory);
            });
    }

    /// <summary>Registers local disk as a named download-only target (<see cref="IDownloadStorage"/>).</summary>
    public static IFileTransferBuilder AddDirectoryDownloadTarget(
        this IFileTransferBuilder builder,
        string name,
        string directory)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        return builder.AddDownloadTarget(name, _ => new DirectoryDownloadStorage(directory));
    }

    /// <summary>Registers local disk as a named download-only target (<see cref="IDownloadStorage"/>) resolved from <see cref="IServiceProvider"/>.</summary>
    public static IFileTransferBuilder AddDirectoryDownloadTarget(
        this IFileTransferBuilder builder,
        string name,
        Func<IServiceProvider, string> directoryFactory)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(directoryFactory);
        return builder.AddDownloadTarget(
            name,
            provider =>
            {
                var directory = directoryFactory(provider);
                ArgumentException.ThrowIfNullOrWhiteSpace(directory);
                return new DirectoryDownloadStorage(directory);
            });
    }

    /// <summary>Registers local disk as both a named upload target and a named download target.</summary>
    public static IFileTransferBuilder AddDirectoryTarget(
        this IFileTransferBuilder builder,
        string name,
        string directory) =>
        builder.AddDirectoryUploadTarget(name, directory)
            .AddDirectoryDownloadTarget(name, directory);

    /// <summary>Registers local disk as both a named upload target and a named download target resolved from <see cref="IServiceProvider"/>.</summary>
    public static IFileTransferBuilder AddDirectoryTarget(
        this IFileTransferBuilder builder,
        string name,
        Func<IServiceProvider, string> directoryFactory) =>
        builder.AddDirectoryUploadTarget(name, directoryFactory)
            .AddDirectoryDownloadTarget(name, directoryFactory);

    /// <summary>Registers a named pipeline with its own private staging directory.</summary>
    public static IServiceCollection AddUploads(
        this IServiceCollection services,
        string name,
        UploadStagingOptions staging,
        UploadMimePolicyOptions mime) =>
        services.AddUploads(name, new UploadStaging(staging), mime);

    /// <summary>
    /// Registers a named pipeline. The scanner and MIME detector must be registered under the same name.
    /// Pass the same staging instance to pipelines that share a directory and its admission budget.
    /// </summary>
    public static IServiceCollection AddUploads(
        this IServiceCollection services,
        string name,
        UploadStaging staging,
        UploadMimePolicyOptions mime)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(staging);
        ArgumentNullException.ThrowIfNull(mime);
        ArgumentNullException.ThrowIfNull(mime.AllowedMimeTypes);

        var policyOptions = new UploadMimePolicyOptions
        {
            AllowedMimeTypes = [.. mime.AllowedMimeTypes],
            RequireExtensionMatch = mime.RequireExtensionMatch,
        };
        return services.AddKeyedSingleton<UploadPipeline>(
            name,
            (
                provider,
                key) => new UploadPipeline(
                staging,
                new UploadMimePolicy(provider.GetRequiredKeyedService<IUploadMimeDetector>(key), policyOptions),
                provider.GetRequiredKeyedService<IUploadScanner>(key)));
    }

    /// <summary>Registers local disk as a named upload storage target.</summary>
    public static IServiceCollection AddDirectoryUploadStorage(
        this IServiceCollection services,
        string name,
        string directory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return services.AddKeyedSingleton<IUploadStorage>(name, new DirectoryUploadStorage(directory));
    }

    /// <summary>Registers local disk as a named download storage target.</summary>
    public static IServiceCollection AddDirectoryDownloadStorage(
        this IServiceCollection services,
        string name,
        string directory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return services.AddKeyedSingleton<IDownloadStorage>(name, new DirectoryDownloadStorage(directory));
    }
}
