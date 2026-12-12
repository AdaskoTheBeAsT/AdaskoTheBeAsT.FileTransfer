using System.Data.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AdaskoTheBeAsT.FileTransfer.JobStore.Dapper;

/// <summary>Dependency injection registration extensions for <see cref="DapperUploadJobStore"/>.</summary>
public static class DapperUploadJobStoreServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="DapperUploadJobStore"/> as <see cref="IUploadJobStore"/> (and its segregated ISP interfaces
    /// <see cref="IUploadJobReader"/>, <see cref="IUploadJobWriter"/>, and <see cref="IUploadJobQueryStore"/>),
    /// replacing any default in-memory registration.
    /// </summary>
    public static IServiceCollection AddDapperUploadJobStore(
        this IServiceCollection services,
        Func<DbConnection> connectionFactory,
        IDapperUploadJobSqlDialect dialect,
        Action<DapperUploadJobStoreOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(dialect);

        return services.AddDapperUploadJobStore(
            new DelegateDapperUploadJobConnectionFactory(connectionFactory),
            dialect,
            configure);
    }

    /// <summary>
    /// Registers <see cref="DapperUploadJobStore"/> using a custom <see cref="IDapperUploadJobConnectionFactory"/>
    /// and <see cref="IDapperUploadJobSqlDialect"/>.
    /// </summary>
    public static IServiceCollection AddDapperUploadJobStore(
        this IServiceCollection services,
        IDapperUploadJobConnectionFactory connectionFactory,
        IDapperUploadJobSqlDialect dialect,
        Action<DapperUploadJobStoreOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(dialect);

        var options = new DapperUploadJobStoreOptions();
        configure?.Invoke(options);
        options.Validate();
        var validated = options.Clone();

        services.Replace(ServiceDescriptor.Singleton(connectionFactory));
        services.Replace(ServiceDescriptor.Singleton(dialect));
        services.Replace(ServiceDescriptor.Singleton(validated));
        services.Replace(
            ServiceDescriptor.Singleton<DapperUploadJobSchemaInitializer, DapperUploadJobSchemaInitializer>());
        services.Replace(ServiceDescriptor.Singleton<IUploadJobStore, DapperUploadJobStore>());
        services.Replace(ServiceDescriptor.Singleton<IUploadJobReader>(sp => sp.GetRequiredService<IUploadJobStore>()));
        services.Replace(ServiceDescriptor.Singleton<IUploadJobWriter>(sp => sp.GetRequiredService<IUploadJobStore>()));
        services.Replace(
            ServiceDescriptor.Singleton<IUploadJobQueryStore>(sp => sp.GetRequiredService<IUploadJobStore>()));
        return services;
    }
}
