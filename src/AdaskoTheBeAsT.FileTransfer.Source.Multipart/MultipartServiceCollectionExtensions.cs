using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AdaskoTheBeAsT.FileTransfer.Source.Multipart;

public static class MultipartServiceCollectionExtensions
{
    /// <summary>Registers a streaming multipart upload source under <paramref name="name"/>.</summary>
    public static IFileTransferBuilder AddStreamingMultipartSource(
        this IFileTransferBuilder builder,
        string name,
        StreamingMultipartUploadSourceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var copy = options is null
            ? null
            : new StreamingMultipartUploadSourceOptions
            {
                DefaultLimits = options.DefaultLimits,
                AllowFileSizeManifest = options.AllowFileSizeManifest,
            };
        var reader = new MultipartUploadReader();
        var source = new StreamingMultipartUploadSource(reader, copy);
        return builder.AddSource(name, _ => source);
    }

    /// <summary>Registers a streaming multipart upload source under <paramref name="name"/>.</summary>
    public static IFileTransferBuilder AddStreamingMultipartSource(
        this IFileTransferBuilder builder,
        string name,
        Action<StreamingMultipartUploadSourceOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new StreamingMultipartUploadSourceOptions();
        configure(options);
        return builder.AddStreamingMultipartSource(name, options);
    }

    /// <summary>Registers a named reader for standalone streaming multipart form uploads.</summary>
    public static IServiceCollection AddMultipartUploads(
        this IServiceCollection services,
        string name)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        services.TryAddKeyedSingleton<MultipartUploadReader>(name);
        return services;
    }
}
