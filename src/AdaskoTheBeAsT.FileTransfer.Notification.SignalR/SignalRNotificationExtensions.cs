using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Notification.SignalR;

/// <summary>DI and endpoint registration extensions for SignalR upload progress notifications.</summary>
public static class SignalRNotificationExtensions
{
    /// <summary>Registers SignalR and the <see cref="SignalRUploadProgressTransport"/> notification transport.</summary>
    public static IServiceCollection AddSignalRUploadNotifications(
        this IServiceCollection services,
        Action<HubOptions>? configureHub = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (configureHub is null)
        {
            services.AddSignalR();
        }
        else
        {
            services.AddSignalR(configureHub);
        }

        services.AddUploadProgressTransport<SignalRUploadProgressTransport>();
        return services;
    }

    /// <summary>Registers SignalR and the <see cref="SignalRUploadProgressTransport"/> notification transport.</summary>
    public static IFileTransferBuilder AddSignalRUploadNotifications(
        this IFileTransferBuilder builder,
        Action<HubOptions>? configureHub = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddSignalRUploadNotifications(configureHub);
        return builder;
    }

    /// <summary>Maps the authenticated SignalR upload progress hub with authentication-expiration closure enabled.</summary>
    public static HubEndpointConventionBuilder MapSignalRUploadNotifications(
        this IEndpointRouteBuilder endpoints,
        string pattern)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        return endpoints.MapHub<UploadProgressHub>(
            pattern,
            options => options.CloseOnAuthenticationExpiration = true);
    }
}
