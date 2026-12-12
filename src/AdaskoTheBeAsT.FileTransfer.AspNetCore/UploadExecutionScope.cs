using AdaskoTheBeAsT.Storage.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

/// <summary>
/// Scoped resolver for named FileTransfer sources, pipelines, and storage targets, eliminating raw
/// <see cref="IServiceProvider"/> service-locator lookups inside endpoints, executors, workers, and verdict processors.
/// </summary>
public interface IUploadExecutionScope : IDisposable
{
    IHttpUploadSource GetRequiredSource(string sourceName);

    UploadPipeline GetRequiredPipeline(string pipelineName);

    IUploadStorage GetRequiredUploadStorage(string targetName);

    IUploadStorage? GetUploadStorageOrDefault(string targetName);

    IDownloadStorage? GetDownloadStorageOrDefault(string targetName);

    IPresignedUploadStorage? GetPresignedStorageOrDefault(string targetName);
}

/// <summary>Creates typed <see cref="IUploadExecutionScope"/> instances backed by DI scopes or per-request service providers.</summary>
public interface IUploadExecutionScopeFactory
{
    IUploadExecutionScope CreateScope();

    IUploadExecutionScope FromServiceProvider(IServiceProvider scopedServices);
}

/// <summary>Default <see cref="IUploadExecutionScopeFactory"/> using <see cref="IServiceScopeFactory"/> and <see cref="StorageCapabilityResolver"/>.</summary>
public sealed class DefaultUploadExecutionScopeFactory(
    IServiceScopeFactory scopeFactory) : IUploadExecutionScopeFactory
{
    private readonly IServiceScopeFactory _scopeFactory =
        scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));

    public IUploadExecutionScope CreateScope()
    {
        var scope = _scopeFactory.CreateScope();
        return new DefaultUploadExecutionScope(scope.ServiceProvider, scope);
    }

    public IUploadExecutionScope FromServiceProvider(IServiceProvider scopedServices)
    {
        ArgumentNullException.ThrowIfNull(scopedServices);
        return new DefaultUploadExecutionScope(scopedServices, ownedScope: null);
    }

    private sealed class DefaultUploadExecutionScope(
        IServiceProvider services,
        IServiceScope? ownedScope) : IUploadExecutionScope
    {
        public IHttpUploadSource GetRequiredSource(string sourceName) =>
            services.GetRequiredKeyedService<IHttpUploadSource>(sourceName);

        public UploadPipeline GetRequiredPipeline(string pipelineName) =>
            services.GetRequiredKeyedService<UploadPipeline>(pipelineName);

        public IUploadStorage GetRequiredUploadStorage(string targetName) =>
            services.GetRequiredKeyedService<IUploadStorage>(targetName);

        public IUploadStorage? GetUploadStorageOrDefault(string targetName) =>
            services.GetKeyedService<IUploadStorage>(targetName);

        public IDownloadStorage? GetDownloadStorageOrDefault(string targetName) =>
            services.GetKeyedService<IDownloadStorage>(targetName);

        public IPresignedUploadStorage? GetPresignedStorageOrDefault(string targetName)
        {
            if (services.GetKeyedService<IPresignedUploadStorage>(targetName) is { } direct)
            {
                return direct;
            }

            var uploadStorage = services.GetKeyedService<IUploadStorage>(targetName);
            return StorageCapabilityResolver.TryResolve<IPresignedUploadStorage>(uploadStorage);
        }

        public void Dispose() => ownedScope?.Dispose();
    }
}
