using AdaskoTheBeAsT.FileScan.Abstractions;
using AdaskoTheBeAsT.FileScan.Client.Http;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Scanner.FileScan;

public static class FileScanServiceCollectionExtensions
{
    /// <summary>
    /// Configures remote Layer 2 FileScan WebAPI scanning for the upload pipeline being built,
    /// replacing any previously registered scanners. When <see cref="FileScanUploadScannerOptions.Url"/> is empty,
    /// resolves <see cref="IFileScanScannerClient"/> from <see cref="IServiceProvider"/>.
    /// </summary>
    public static IUploadPipelineBuilder UseFileScanScanner(
        this IUploadPipelineBuilder builder,
        FileScanUploadScannerOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(options);
        var copy = ValidateAndClone(options);
        return builder.UseScanner(provider => CreateScanner(provider, copy));
    }

    /// <summary>
    /// Configures remote Layer 2 FileScan WebAPI scanning using options resolved from <see cref="IServiceProvider"/>,
    /// replacing any previously registered scanners.
    /// </summary>
    public static IUploadPipelineBuilder UseFileScanScanner(
        this IUploadPipelineBuilder builder,
        Func<IServiceProvider, FileScanUploadScannerOptions> optionsFactory)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(optionsFactory);
        return builder.UseScanner(provider =>
        {
            var resolved = optionsFactory(provider)
                           ?? throw new InvalidOperationException(
                               "The FileScan scanner options factory returned null.");
            return CreateScanner(provider, ValidateAndClone(resolved));
        });
    }

    /// <summary>
    /// Adds remote Layer 2 FileScan WebAPI scanning to the upload pipeline being built for multi-scanner composition.
    /// When <see cref="FileScanUploadScannerOptions.Url"/> is empty, resolves <see cref="IFileScanScannerClient"/>
    /// from <see cref="IServiceProvider"/>.
    /// </summary>
    public static IUploadPipelineBuilder AddFileScanScanner(
        this IUploadPipelineBuilder builder,
        FileScanUploadScannerOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(options);
        var copy = ValidateAndClone(options);
        return builder.AddScanner(provider => CreateScanner(provider, copy));
    }

    /// <summary>
    /// Adds remote Layer 2 FileScan WebAPI scanning using options resolved from <see cref="IServiceProvider"/>
    /// for multi-scanner composition.
    /// </summary>
    public static IUploadPipelineBuilder AddFileScanScanner(
        this IUploadPipelineBuilder builder,
        Func<IServiceProvider, FileScanUploadScannerOptions> optionsFactory)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(optionsFactory);
        return builder.AddScanner(provider =>
        {
            var resolved = optionsFactory(provider)
                           ?? throw new InvalidOperationException(
                               "The FileScan scanner options factory returned null.");
            return CreateScanner(provider, ValidateAndClone(resolved));
        });
    }

    /// <summary>Registers a remote Layer 2 FileScan WebAPI scanner under the name of an upload pipeline.</summary>
    public static IServiceCollection AddFileScanUploadScanner(
        this IServiceCollection services,
        string name,
        FileScanUploadScannerOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(options);
        var copy = ValidateAndClone(options);
        return services.AddKeyedSingleton<IUploadScanner>(
            name,
            (
                provider,
                _) => CreateScanner(provider, copy));
    }

    /// <summary>
    /// Configures scanning using the registered in-process Layer 2 <see cref="IScanEngine"/> (for example
    /// <c>ClamAvScanEngine</c>, <c>YaraXScanEngine</c>, <c>YaraXRemoteScanEngine</c>, or <c>CompositeScanEngine</c>),
    /// replacing any previously registered scanners.
    /// </summary>
    public static IUploadPipelineBuilder UseFileScanEngine(
        this IUploadPipelineBuilder builder,
        FileScanEngineUploadScannerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var copy = FileScanEngineUploadScanner.ValidateAndCloneOptions(options);
        return builder.UseScanner(provider =>
            new FileScanEngineUploadScanner(provider.GetRequiredService<IScanEngine>(), copy));
    }

    /// <summary>
    /// Configures scanning using an in-process Layer 2 <see cref="IScanEngine"/> resolved by
    /// <paramref name="engineFactory"/>, replacing any previously registered scanners.
    /// </summary>
    public static IUploadPipelineBuilder UseFileScanEngine(
        this IUploadPipelineBuilder builder,
        Func<IServiceProvider, IScanEngine> engineFactory,
        FileScanEngineUploadScannerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(engineFactory);
        var copy = FileScanEngineUploadScanner.ValidateAndCloneOptions(options);
        return builder.UseScanner(provider =>
        {
            var engine = engineFactory(provider)
                         ?? throw new InvalidOperationException("The FileScan engine factory returned null.");
            return new FileScanEngineUploadScanner(engine, copy);
        });
    }

    /// <summary>
    /// Configures scanning using a specific registered <typeparamref name="TEngine"/> implementation,
    /// replacing any previously registered scanners.
    /// </summary>
    public static IUploadPipelineBuilder UseFileScanEngine<TEngine>(
        this IUploadPipelineBuilder builder,
        FileScanEngineUploadScannerOptions? options = null)
        where TEngine : class, IScanEngine
    {
        ArgumentNullException.ThrowIfNull(builder);
        var copy = FileScanEngineUploadScanner.ValidateAndCloneOptions(options);
        return builder.UseScanner(provider =>
            new FileScanEngineUploadScanner(provider.GetRequiredService<TEngine>(), copy));
    }

    /// <summary>
    /// Adds the registered in-process Layer 2 <see cref="IScanEngine"/> to the upload pipeline for
    /// multi-scanner composition.
    /// </summary>
    public static IUploadPipelineBuilder AddFileScanEngine(
        this IUploadPipelineBuilder builder,
        FileScanEngineUploadScannerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var copy = FileScanEngineUploadScanner.ValidateAndCloneOptions(options);
        return builder.AddScanner(provider =>
            new FileScanEngineUploadScanner(provider.GetRequiredService<IScanEngine>(), copy));
    }

    /// <summary>
    /// Adds an in-process Layer 2 <see cref="IScanEngine"/> resolved by <paramref name="engineFactory"/>
    /// to the upload pipeline for multi-scanner composition.
    /// </summary>
    public static IUploadPipelineBuilder AddFileScanEngine(
        this IUploadPipelineBuilder builder,
        Func<IServiceProvider, IScanEngine> engineFactory,
        FileScanEngineUploadScannerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(engineFactory);
        var copy = FileScanEngineUploadScanner.ValidateAndCloneOptions(options);
        return builder.AddScanner(provider =>
        {
            var engine = engineFactory(provider)
                         ?? throw new InvalidOperationException("The FileScan engine factory returned null.");
            return new FileScanEngineUploadScanner(engine, copy);
        });
    }

    /// <summary>
    /// Adds a specific registered <typeparamref name="TEngine"/> implementation to the upload pipeline for
    /// multi-scanner composition.
    /// </summary>
    public static IUploadPipelineBuilder AddFileScanEngine<TEngine>(
        this IUploadPipelineBuilder builder,
        FileScanEngineUploadScannerOptions? options = null)
        where TEngine : class, IScanEngine
    {
        ArgumentNullException.ThrowIfNull(builder);
        var copy = FileScanEngineUploadScanner.ValidateAndCloneOptions(options);
        return builder.AddScanner(provider =>
            new FileScanEngineUploadScanner(provider.GetRequiredService<TEngine>(), copy));
    }

    /// <summary>
    /// Registers an in-process Layer 2 <see cref="IScanEngine"/> adapter under the name of an upload pipeline.
    /// </summary>
    public static IServiceCollection AddFileScanEngineUploadScanner(
        this IServiceCollection services,
        string name,
        FileScanEngineUploadScannerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var copy = FileScanEngineUploadScanner.ValidateAndCloneOptions(options);
        return services.AddKeyedSingleton<IUploadScanner>(
            name,
            (
                provider,
                _) => new FileScanEngineUploadScanner(provider.GetRequiredService<IScanEngine>(), copy));
    }

    private static FileScanUploadScannerOptions ValidateAndClone(FileScanUploadScannerOptions options)
    {
        var copy = FileScanUploadScanner.CloneOptions(options);
        FileScanUploadScanner.ValidateOptions(copy, requireUrl: false);
        return copy;
    }

    private static FileScanUploadScanner CreateScanner(
        IServiceProvider provider,
        FileScanUploadScannerOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Url))
        {
            var client = provider.GetRequiredService<IFileScanScannerClient>();
            return new FileScanUploadScanner(client, options);
        }

        return new FileScanUploadScanner(options);
    }
}
