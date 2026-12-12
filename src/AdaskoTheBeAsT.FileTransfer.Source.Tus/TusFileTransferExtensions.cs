using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AdaskoTheBeAsT.FileTransfer.Source.Tus;

public static class TusFileTransferExtensions
{
    /// <summary>Registers a named disk-backed <see cref="ITusUploadStore"/>.</summary>
    public static IFileTransferBuilder AddTusDiskStore(
        this IFileTransferBuilder builder,
        string name,
        DiskTusUploadStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(options);
        var store = new DiskTusUploadStore(options);
        return builder.AddTusStore(name, _ => store);
    }

    /// <summary>Registers a named disk-backed <see cref="ITusUploadStore"/> using options resolved from <see cref="IServiceProvider"/>.</summary>
    public static IFileTransferBuilder AddTusDiskStore(
        this IFileTransferBuilder builder,
        string name,
        Func<IServiceProvider, DiskTusUploadStoreOptions> optionsFactory)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(optionsFactory);
        return builder.AddTusStore(
            name,
            provider => new DiskTusUploadStore(
                optionsFactory(provider) ?? throw new InvalidOperationException(
                    $"The Tus disk store options factory for '{name}' returned null.")));
    }

    /// <summary>Registers a named <see cref="ITusUploadStore"/> using a factory.</summary>
    public static IFileTransferBuilder AddTusStore(
        this IFileTransferBuilder builder,
        string name,
        Func<IServiceProvider, ITusUploadStore> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton) =>
        RegisterStore(builder, name, factory, lifetime, allowReplace: false);

    /// <summary>Replaces a named <see cref="ITusUploadStore"/> registration, typically for test overrides.</summary>
    public static IFileTransferBuilder ReplaceTusStore(
        this IFileTransferBuilder builder,
        string name,
        Func<IServiceProvider, ITusUploadStore> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton) =>
        RegisterStore(builder, name, factory, lifetime, allowReplace: true);

    /// <summary>Maps a Tus 1.0.0 resumable upload route group (<c>OPTIONS</c>, <c>POST</c>, <c>HEAD</c>, <c>PATCH</c>, <c>DELETE</c>) wired to a named store, pipeline, and storage target.</summary>
    public static RouteGroupBuilder MapTusUpload(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        Action<TusUploadEndpointOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new TusUploadEndpointOptions();
        configure(options);
        return endpoints.MapTusUpload(pattern, options);
    }

    /// <summary>Maps a Tus 1.0.0 resumable upload route group (<c>OPTIONS</c>, <c>POST</c>, <c>HEAD</c>, <c>PATCH</c>, <c>DELETE</c>) wired to a named store, pipeline, and storage target.</summary>
    public static RouteGroupBuilder MapTusUpload(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        TusUploadEndpointOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.StoreName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.PipelineName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.TargetName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.AuthorizationPolicy);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.SessionExpiration, TimeSpan.Zero);
        options.Limits?.Validate();

        ValidateRegistrations(endpoints.ServiceProvider, options);

        var basePattern = pattern.TrimEnd('/');
        if (basePattern.Length == 0)
        {
            basePattern = "/";
        }

        var configuredLimits = options.Limits ?? new UploadLimits();
        var executor = endpoints.ServiceProvider.GetService<ITusUploadExecutor>() ?? new DefaultTusUploadExecutor();
        var group = endpoints.MapGroup(basePattern);
        group.RequireAuthorization(options.AuthorizationPolicy).RequireAuthorization();

        group.MapMethods(
            string.Empty,
            ["OPTIONS"],
            (HttpContext context) => executor.HandleOptions(context, options.PipelineName, configuredLimits));

        group.MapPost(
            string.Empty,
            (Delegate)((HttpContext context) => executor.HandleCreateAsync(context, options, configuredLimits)));

        group.MapMethods(
            "/{uploadId}",
            ["HEAD"],
            (
                HttpContext context,
                string uploadId) => executor.HandleHeadAsync(context, options, uploadId));

        group.MapMethods(
            "/{uploadId}",
            ["PATCH"],
            (
                HttpContext context,
                string uploadId) => executor.HandlePatchAsync(context, options, configuredLimits, uploadId));

        group.MapDelete(
            "/{uploadId}",
            (
                HttpContext context,
                string uploadId) => executor.HandleDeleteAsync(context, options, uploadId));

        return group;
    }

    private static IFileTransferBuilder RegisterStore(
        IFileTransferBuilder builder,
        string name,
        Func<IServiceProvider, ITusUploadStore> factory,
        ServiceLifetime lifetime,
        bool allowReplace)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);
        if (!Enum.IsDefined(lifetime))
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime));
        }

        builder.Services.TryAddSingleton<ITusUploadExecutor, DefaultTusUploadExecutor>();

        if (allowReplace)
        {
            RemoveKeyed(builder.Services, typeof(ITusUploadStore), name);
        }
        else if (HasKeyed(builder.Services, typeof(ITusUploadStore), name))
        {
            throw new InvalidOperationException($"A Tus upload store named '{name}' is already registered.");
        }

        builder.Services.Add(
            new ServiceDescriptor(
                typeof(ITusUploadStore),
                name,
                (
                        provider,
                        _) => factory(provider)
                              ?? throw new InvalidOperationException(
                                  $"The Tus upload store factory for '{name}' returned null."),
                lifetime));
        return builder;
    }

    private static void ValidateRegistrations(
        IServiceProvider serviceProvider,
        TusUploadEndpointOptions options)
    {
        if (serviceProvider.GetService<IServiceProviderIsKeyedService>() is { } keyedServices)
        {
            RequireNamedService<ITusUploadStore>(keyedServices, options.StoreName, "Tus upload store");
            RequireNamedService<UploadPipeline>(keyedServices, options.PipelineName, "upload pipeline");
            RequireNamedService<IUploadStorage>(keyedServices, options.TargetName, "upload target");
        }

        serviceProvider.GetService<IFileTransferRegistry>()?.ValidatePipeline(options.PipelineName);
    }

    private static void RequireNamedService<T>(
        IServiceProviderIsKeyedService services,
        string name,
        string label)
    {
        if (!services.IsKeyedService(typeof(T), name))
        {
            throw new InvalidOperationException($"No {label} ({typeof(T).Name}) is registered with the name '{name}'.");
        }
    }

    private static bool HasKeyed(
        IServiceCollection services,
        Type serviceType,
        object serviceKey)
    {
        for (var i = 0; i < services.Count; i++)
        {
            var descriptor = services[i];
            if (descriptor.IsKeyedService
                && descriptor.ServiceType == serviceType
                && Equals(descriptor.ServiceKey, serviceKey))
            {
                return true;
            }
        }

        return false;
    }

    private static void RemoveKeyed(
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
}
