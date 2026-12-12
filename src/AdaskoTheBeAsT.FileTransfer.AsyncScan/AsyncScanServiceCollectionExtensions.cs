using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AdaskoTheBeAsT.FileTransfer.AsyncScan;

/// <summary>DI registration extensions for Mode 2B cloud async scanning, verdict consumers, Mode 3 storage triggers, and messaging domain events.</summary>
public static class AsyncScanServiceCollectionExtensions
{
    /// <summary>Registers <see cref="MessagingAsyncScanDispatcher"/> as <see cref="IAsyncScanDispatcher"/>.</summary>
    public static IServiceCollection AddMessagingAsyncScanDispatcher(
        this IServiceCollection services,
        Action<MessagingAsyncScanDispatcherOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new MessagingAsyncScanDispatcherOptions();
        configure?.Invoke(options);

        services.AddAsyncUploadProcessing();
        services.AddSingleton(options);
        services.Replace(ServiceDescriptor.Singleton<IAsyncScanDispatcher, MessagingAsyncScanDispatcher>());
        return services;
    }

    /// <summary>Fluent builder overload calling <see cref="AddMessagingAsyncScanDispatcher(IServiceCollection, Action{MessagingAsyncScanDispatcherOptions}?)"/>.</summary>
    public static IFileTransferBuilder AddMessagingAsyncScanDispatcher(
        this IFileTransferBuilder builder,
        Action<MessagingAsyncScanDispatcherOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddMessagingAsyncScanDispatcher(configure);
        return builder;
    }

    /// <summary>Registers <see cref="IVerdictEvaluator"/> and <see cref="IFileScanVerdictProcessor"/> (<see cref="FileScanVerdictProcessor"/>) for Mode 2B/3 verdict handling.</summary>
    public static IServiceCollection AddFileScanVerdictProcessor(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddAsyncUploadProcessing();
        services.TryAddSingleton<IVerdictEvaluator, DefaultVerdictEvaluator>();
        services.TryAddSingleton<FileScanVerdictProcessor>();
        services.TryAddSingleton<IFileScanVerdictProcessor>(sp => sp.GetRequiredService<FileScanVerdictProcessor>());
        return services;
    }

    /// <summary>Fluent builder overload calling <see cref="AddFileScanVerdictProcessor(IServiceCollection)"/>.</summary>
    public static IFileTransferBuilder AddFileScanVerdictProcessor(this IFileTransferBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddFileScanVerdictProcessor();
        return builder;
    }

    /// <summary>Registers <see cref="FileScanVerdictConsumerWorker"/> consuming <c>ScanJobResult</c> leases from a Layer 0 <c>IMessageSource</c>.</summary>
    public static IServiceCollection AddFileScanVerdictConsumer(
        this IServiceCollection services,
        Action<FileScanVerdictConsumerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new FileScanVerdictConsumerOptions();
        configure?.Invoke(options);

        services.AddFileScanVerdictProcessor();
        services.AddSingleton(options);
        services.TryAddSingleton<FileScanVerdictConsumerWorker>();
        services.AddHostedService(sp => sp.GetRequiredService<FileScanVerdictConsumerWorker>());
        return services;
    }

    /// <summary>Fluent builder overload calling <see cref="AddFileScanVerdictConsumer(IServiceCollection, Action{FileScanVerdictConsumerOptions}?)"/>.</summary>
    public static IFileTransferBuilder AddFileScanVerdictConsumer(
        this IFileTransferBuilder builder,
        Action<FileScanVerdictConsumerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddFileScanVerdictConsumer(configure);
        return builder;
    }

    /// <summary>Registers <see cref="IStorageEventDirectUploadHandler"/> and <see cref="StorageEventDirectUploadConsumerWorker"/> for Mode 3 cloud bucket notification triggers.</summary>
    public static IServiceCollection AddStorageEventDirectUploadConsumer(
        this IServiceCollection services,
        Action<StorageEventDirectUploadConsumerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new StorageEventDirectUploadConsumerOptions();
        configure?.Invoke(options);

        services.AddAsyncUploadProcessing();
        services.AddSingleton(options);
        services.TryAddSingleton<IStorageEventDirectUploadHandler, DefaultStorageEventDirectUploadHandler>();
        services.TryAddSingleton<StorageEventDirectUploadConsumerWorker>();
        services.AddHostedService(sp => sp.GetRequiredService<StorageEventDirectUploadConsumerWorker>());
        return services;
    }

    /// <summary>Fluent builder overload calling <see cref="AddStorageEventDirectUploadConsumer(IServiceCollection, Action{StorageEventDirectUploadConsumerOptions}?)"/>.</summary>
    public static IFileTransferBuilder AddStorageEventDirectUploadConsumer(
        this IFileTransferBuilder builder,
        Action<StorageEventDirectUploadConsumerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddStorageEventDirectUploadConsumer(configure);
        return builder;
    }

    /// <summary>Registers <see cref="MessagingUploadEventPublisher"/> as <see cref="IUploadEventPublisher"/>.</summary>
    public static IServiceCollection AddMessagingUploadEventPublisher(
        this IServiceCollection services,
        Action<MessagingUploadEventPublisherOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new MessagingUploadEventPublisherOptions();
        configure?.Invoke(options);

        services.AddSingleton(options);
        services.Replace(ServiceDescriptor.Singleton<IUploadEventPublisher, MessagingUploadEventPublisher>());
        return services;
    }

    /// <summary>Fluent builder overload calling <see cref="AddMessagingUploadEventPublisher(IServiceCollection, Action{MessagingUploadEventPublisherOptions}?)"/>.</summary>
    public static IFileTransferBuilder AddMessagingUploadEventPublisher(
        this IFileTransferBuilder builder,
        Action<MessagingUploadEventPublisherOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddMessagingUploadEventPublisher(configure);
        return builder;
    }
}
