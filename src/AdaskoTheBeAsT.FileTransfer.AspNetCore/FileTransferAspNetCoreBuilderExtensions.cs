using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

public static class FileTransferAspNetCoreBuilderExtensions
{
    /// <summary>Registers ASP.NET Core HTTP upload/download execution and composite progress notifier services.</summary>
    public static IFileTransferBuilder AddAspNetCoreEndpoints(this IFileTransferBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddUploadEndpoints();
        return builder;
    }

    /// <summary>Registers a named <see cref="IHttpUploadSource"/> using a factory.</summary>
    public static IFileTransferBuilder AddSource(
        this IFileTransferBuilder builder,
        string name,
        Func<IServiceProvider, IHttpUploadSource> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton) =>
        RegisterSourceFactory(builder, name, factory, lifetime, allowReplace: false);

    /// <summary>Registers a named <see cref="IHttpUploadSource"/> resolved by type.</summary>
    public static IFileTransferBuilder AddSource<TSource>(
        this IFileTransferBuilder builder,
        string name,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TSource : class, IHttpUploadSource =>
        RegisterSourceType<TSource>(builder, name, lifetime, allowReplace: false);

    /// <summary>Replaces a named <see cref="IHttpUploadSource"/> registration using a factory, typically for test overrides.</summary>
    public static IFileTransferBuilder ReplaceSource(
        this IFileTransferBuilder builder,
        string name,
        Func<IServiceProvider, IHttpUploadSource> factory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton) =>
        RegisterSourceFactory(builder, name, factory, lifetime, allowReplace: true);

    /// <summary>Replaces a named <see cref="IHttpUploadSource"/> registration by type, typically for test overrides.</summary>
    public static IFileTransferBuilder ReplaceSource<TSource>(
        this IFileTransferBuilder builder,
        string name,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TSource : class, IHttpUploadSource =>
        RegisterSourceType<TSource>(builder, name, lifetime, allowReplace: true);

    /// <summary>Registers ASP.NET Core's buffered <see cref="Microsoft.AspNetCore.Http.IFormFile"/> upload source under <paramref name="name"/>.</summary>
    public static IFileTransferBuilder AddBufferedFormSource(
        this IFileTransferBuilder builder,
        string name,
        BufferedFormUploadSourceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var source = new BufferedFormUploadSource(options);
        return builder.AddSource(name, _ => source);
    }

    /// <summary>Registers ASP.NET Core's buffered <see cref="Microsoft.AspNetCore.Http.IFormFile"/> upload source under <paramref name="name"/>.</summary>
    public static IFileTransferBuilder AddBufferedFormSource(
        this IFileTransferBuilder builder,
        string name,
        Action<BufferedFormUploadSourceOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new BufferedFormUploadSourceOptions();
        configure(options);
        return builder.AddBufferedFormSource(name, options);
    }

    private static IFileTransferBuilder RegisterSourceFactory(
        IFileTransferBuilder builder,
        string name,
        Func<IServiceProvider, IHttpUploadSource> factory,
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

        var registry = FileTransferRegistry.GetOrAdd(builder.Services);
        if (allowReplace)
        {
            RemoveKeyed(builder.Services, typeof(IHttpUploadSource), name);
            registry.ReplaceSource(name);
        }
        else
        {
            registry.RegisterSource(name);
        }

        builder.Services.Add(
            new ServiceDescriptor(
                typeof(IHttpUploadSource),
                name,
                (
                        provider,
                        _) => factory(provider)
                              ?? throw new InvalidOperationException(
                                  $"The upload source factory for '{name}' returned null."),
                lifetime));
        return builder;
    }

    private static IFileTransferBuilder RegisterSourceType<TSource>(
        IFileTransferBuilder builder,
        string name,
        ServiceLifetime lifetime,
        bool allowReplace)
        where TSource : class, IHttpUploadSource
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!Enum.IsDefined(lifetime))
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime));
        }

        var registry = FileTransferRegistry.GetOrAdd(builder.Services);
        if (allowReplace)
        {
            RemoveKeyed(builder.Services, typeof(IHttpUploadSource), name);
            registry.ReplaceSource(name);
        }
        else
        {
            registry.RegisterSource(name);
        }

        builder.Services.Add(new ServiceDescriptor(typeof(IHttpUploadSource), name, typeof(TSource), lifetime));
        return builder;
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
