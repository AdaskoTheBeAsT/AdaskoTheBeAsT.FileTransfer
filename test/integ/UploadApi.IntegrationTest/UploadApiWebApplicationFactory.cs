using System.Runtime.ExceptionServices;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace UploadApi.IntegrationTest;

internal sealed class UploadApiWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly Action<IWebHostBuilder>? _configureWebHost;
    private readonly Action? _beforeHostStart;
    private ExceptionDispatchInfo? _startupValidationFailure;

    public UploadApiWebApplicationFactory(
        Action<IWebHostBuilder>? configureWebHost = null,
        Action? beforeHostStart = null)
    {
        _configureWebHost = configureWebHost;
        _beforeHostStart = beforeHostStart;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        _configureWebHost?.Invoke(builder);

        // Work around dotnet/aspnetcore#69684 and #71052: DeferredHost.StartAsync can race with
        // HostExtensions.RunAsync disposing IServiceProvider after a ValidateOnStart failure,
        // masking the real OptionsValidationException with ObjectDisposedException.
        builder.ConfigureServices(services => WrapStartupValidators(services, RecordStartupValidationFailure));
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var host = builder.Build();
        _beforeHostStart?.Invoke();

        try
        {
            host.Start();
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _startupValidationFailure) is { } failure)
        {
            failure.Throw();
        }

        return host;
    }

    private static void WrapStartupValidators(
        IServiceCollection services,
        Action<ExceptionDispatchInfo> onFailure)
    {
        var asyncDescriptors = services
            .Where(static d => !d.IsKeyedService && d.ServiceType == typeof(IAsyncStartupValidator))
            .ToArray();

        if (asyncDescriptors.Length == 0)
        {
            return;
        }

        // Remove the legacy IStartupValidator compatibility alias so Host.StartAsync executes the
        // wrapped IAsyncStartupValidator registrations instead of falling back to the unwrapped sync alias.
        for (var i = services.Count - 1; i >= 0; i--)
        {
            var descriptor = services[i];
            if (descriptor.IsKeyedService)
            {
                continue;
            }

            var serviceType = descriptor.ServiceType;
            if (serviceType == typeof(IAsyncStartupValidator)
                || string.Equals(
                    serviceType.FullName,
                    "Microsoft.Extensions.Options.IStartupValidator",
                    StringComparison.Ordinal))
            {
                services.RemoveAt(i);
            }
        }

        foreach (var descriptor in asyncDescriptors)
        {
            services.Add(
                ServiceDescriptor.Describe(
                    typeof(IAsyncStartupValidator),
                    sp => new CapturingAsyncStartupValidator(
                        ResolveValidator(sp, descriptor),
                        onFailure),
                    descriptor.Lifetime));
        }
    }

    private static IAsyncStartupValidator ResolveValidator(
        IServiceProvider services,
        ServiceDescriptor descriptor)
    {
        if (descriptor.ImplementationInstance is IAsyncStartupValidator instance)
        {
            return instance;
        }

        if (descriptor.ImplementationFactory is not null)
        {
            return (IAsyncStartupValidator)descriptor.ImplementationFactory(services);
        }

        if (descriptor.ImplementationType is not null)
        {
            return (IAsyncStartupValidator)ActivatorUtilities.CreateInstance(
                services,
                descriptor.ImplementationType);
        }

        throw new InvalidOperationException("Unsupported IAsyncStartupValidator service descriptor.");
    }

    private void RecordStartupValidationFailure(ExceptionDispatchInfo failure) =>
        Interlocked.CompareExchange(ref _startupValidationFailure, failure, comparand: null);
}
