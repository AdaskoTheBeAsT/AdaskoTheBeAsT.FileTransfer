using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace AdaskoTheBeAsT.FileTransfer.Notification.Sse;

/// <summary>DI and Minimal API endpoint extensions for Server-Sent Events (SSE) upload progress notifications.</summary>
public static class SseNotificationExtensions
{
    /// <summary>
    /// Registers <see cref="SseUploadNotificationOptions"/>, the default <see cref="InMemoryUploadProgressStreamBroker"/>
    /// (for both <see cref="IUploadProgressStreamPublisher"/> and <see cref="IUploadProgressStreamSubscriber"/> unless
    /// overridden by a custom backplane), and <see cref="SseUploadProgressTransport"/>.
    /// </summary>
    public static IServiceCollection AddSseUploadNotifications(
        this IServiceCollection services,
        Action<SseUploadNotificationOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new SseUploadNotificationOptions();
        configure?.Invoke(options);
        options.Validate();

        services.TryAddSingleton(TimeProvider.System);
        services.Replace(ServiceDescriptor.Singleton(options));
        services.TryAddSingleton<InMemoryUploadProgressStreamBroker>();
        services.TryAddSingleton<IUploadProgressStreamPublisher>(sp =>
            sp.GetRequiredService<InMemoryUploadProgressStreamBroker>());
        services.TryAddSingleton<IUploadProgressStreamSubscriber>(sp =>
            sp.GetRequiredService<InMemoryUploadProgressStreamBroker>());
        services.AddUploadProgressTransport<SseUploadProgressTransport>();
        return services;
    }

    /// <summary>Registers SSE upload notification services and <see cref="SseUploadProgressTransport"/>.</summary>
    public static IFileTransferBuilder AddSseUploadNotifications(
        this IFileTransferBuilder builder,
        Action<SseUploadNotificationOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddSseUploadNotifications(configure);
        return builder;
    }

    /// <summary>
    /// Maps an authenticated user-scoped Server-Sent Events endpoint (<c>text/event-stream</c>) streaming
    /// live upload progress notifications with optional <c>?operationId={guid}</c> filtering.
    /// </summary>
    public static RouteHandlerBuilder MapSseUploadNotifications(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        string authorizationPolicy)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentException.ThrowIfNullOrWhiteSpace(authorizationPolicy);

        ValidateRegistrations(endpoints.ServiceProvider);

        return endpoints.MapGet(
                pattern,
                (
                    HttpContext context,
                    IUploadProgressStreamSubscriber subscriber,
                    SseUploadNotificationOptions options,
                    TimeProvider timeProvider) => HandleSseRequestAsync(context, subscriber, options, timeProvider))
            .RequireAuthorization(authorizationPolicy)
            .RequireAuthorization();
    }

    private static async Task<IResult> HandleSseRequestAsync(
        HttpContext context,
        IUploadProgressStreamSubscriber subscriber,
        SseUploadNotificationOptions options,
        TimeProvider timeProvider)
    {
        if (context.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 } userId)
        {
            return Results.Forbid();
        }

        if (!TryParseOptionalOperationId(context.Request.Query, out var operationId))
        {
            return Results.BadRequest(new { error = "InvalidUploadId" });
        }

        var (authExpired, effectiveDuration) = await ResolveStreamDurationAsync(context, options, timeProvider)
            .ConfigureAwait(false);
        if (authExpired)
        {
            return Results.Unauthorized();
        }

        var lifetimeToken = context.RequestServices.GetService<IHostApplicationLifetime>()?.ApplicationStopping
                            ?? CancellationToken.None;
        var timeoutCts = new CancellationTokenSource(effectiveDuration, timeProvider);
        CancellationTokenSource? streamCts = null;

        try
        {
            streamCts = lifetimeToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(
                    context.RequestAborted,
                    lifetimeToken,
                    timeoutCts.Token)
                : CancellationTokenSource.CreateLinkedTokenSource(
                    context.RequestAborted,
                    timeoutCts.Token);

            var messages = subscriber.SubscribeAsync(userId, operationId, streamCts.Token);

            // Disable reverse-proxy response buffering (Nginx / YARP) so SSE frames flush immediately.
            context.Response.Headers["X-Accel-Buffering"] = "no";

            return TypedResults.ServerSentEvents(
                StreamWithHeartbeatsAsync(
                    messages,
                    streamCts,
                    timeoutCts,
                    options.HeartbeatInterval,
                    timeProvider,
                    context.RequestAborted));
        }
        catch (SseConnectionLimitExceededException)
        {
            streamCts?.Dispose();
            timeoutCts.Dispose();
            return Results.Json(
                new { error = "TooManyConnections" },
                statusCode: StatusCodes.Status429TooManyRequests);
        }
        catch
        {
            streamCts?.Dispose();
            timeoutCts.Dispose();
            throw;
        }
    }

    private static bool TryParseOptionalOperationId(
        IQueryCollection query,
        out Guid? operationId)
    {
        operationId = null;
        if (!query.TryGetValue("operationId", out var values) || values.Count == 0)
        {
            return true;
        }

        if (values.Count != 1 || !Guid.TryParseExact(values[0], "D", out var parsed) || parsed == Guid.Empty)
        {
            return false;
        }

        operationId = parsed;
        return true;
    }

    private static async Task<(bool AuthExpired, TimeSpan Duration)> ResolveStreamDurationAsync(
        HttpContext context,
        SseUploadNotificationOptions options,
        TimeProvider timeProvider)
    {
        var duration = options.MaxConnectionDuration;
        try
        {
            var auth = await context.AuthenticateAsync().ConfigureAwait(false);
            if (auth.Succeeded && auth.Properties?.ExpiresUtc is { } expiresUtc)
            {
                var remaining = expiresUtc - timeProvider.GetUtcNow();
                if (remaining <= TimeSpan.Zero)
                {
                    return (true, TimeSpan.Zero);
                }

                if (remaining < duration)
                {
                    duration = remaining;
                }
            }
        }
        catch (InvalidOperationException)
        {
            // No default authentication scheme is configured; fall back to MaxConnectionDuration.
        }

        return (false, duration);
    }

    private static async IAsyncEnumerable<SseItem<object>> StreamWithHeartbeatsAsync(
        IAsyncEnumerable<UploadProgressStreamMessage> messages,
        CancellationTokenSource streamCts,
        CancellationTokenSource timeoutCts,
        TimeSpan? heartbeatInterval,
        TimeProvider timeProvider,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var ownedTimeoutCts = timeoutCts;
        using var ownedCts = streamCts;
        using var linked = CreateLinkedStreamTokenSource(ownedCts, cancellationToken);
        var token = linked?.Token ?? ownedCts.Token;

        // Yield an initial heartbeat immediately after subscription is registered so HTTP response
        // headers flush at once and clients awaiting EventSource.onopen / fetch() never stall.
        yield return CreateHeartbeat(timeProvider);

        using var timer = CreateHeartbeatTimer(heartbeatInterval, timeProvider);
        var enumerator = messages.GetAsyncEnumerator(token);
        Task<bool>? moveNextTask = null;
        Task<bool>? timerTask = null;

        try
        {
            while (!token.IsCancellationRequested)
            {
                var step = await ReadNextSseItemAsync(
                    enumerator,
                    timer,
                    timeProvider,
                    moveNextTask,
                    timerTask,
                    token).ConfigureAwait(false);
                moveNextTask = step.MoveNextTask;
                timerTask = step.TimerTask;

                if (step.Ended)
                {
                    yield break;
                }

                if (step.Item.HasValue)
                {
                    yield return step.Item.Value;
                }
            }
        }
        finally
        {
            await DisposeEnumeratorSafelyAsync(enumerator, ownedCts, moveNextTask).ConfigureAwait(false);
        }
    }

    private static CancellationTokenSource? CreateLinkedStreamTokenSource(
        CancellationTokenSource ownedCts,
        CancellationToken cancellationToken) =>
        cancellationToken.CanBeCanceled && cancellationToken != ownedCts.Token
            ? CancellationTokenSource.CreateLinkedTokenSource(ownedCts.Token, cancellationToken)
            : null;

    private static PeriodicTimer? CreateHeartbeatTimer(
        TimeSpan? heartbeatInterval,
        TimeProvider timeProvider) =>
        heartbeatInterval is { } interval
        && interval != Timeout.InfiniteTimeSpan
        && interval > TimeSpan.Zero
            ? new PeriodicTimer(interval, timeProvider)
            : null;

    private static async Task<(bool Ended, SseItem<object>? Item, Task<bool>? MoveNextTask, Task<bool>? TimerTask)>
        ReadNextSseItemAsync(
            IAsyncEnumerator<UploadProgressStreamMessage> enumerator,
            PeriodicTimer? timer,
            TimeProvider timeProvider,
            Task<bool>? moveNextTask,
            Task<bool>? timerTask,
            CancellationToken token)
    {
        moveNextTask ??= enumerator.MoveNextAsync().AsTask();
        if (timer is not null)
        {
            timerTask ??= timer.WaitForNextTickAsync(token).AsTask();
        }

        try
        {
            var completed = timerTask is null
                ? moveNextTask
                : await Task.WhenAny(moveNextTask, timerTask).ConfigureAwait(false);

            if (completed == moveNextTask)
            {
                var (ended, item) = await ConsumeMessageAsync(enumerator, moveNextTask).ConfigureAwait(false);
                return (ended, item, null, timerTask);
            }

            var heartbeat = await ConsumeHeartbeatAsync(timerTask!, timeProvider).ConfigureAwait(false);
            return (false, heartbeat, moveNextTask, null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return (true, null, moveNextTask, timerTask);
        }
    }

    private static async Task<(bool Ended, SseItem<object>? Item)> ConsumeMessageAsync(
        IAsyncEnumerator<UploadProgressStreamMessage> enumerator,
        Task<bool> moveNextTask)
    {
        if (!await moveNextTask.ConfigureAwait(false))
        {
            return (true, null);
        }

        var message = enumerator.Current;
        return (false, new SseItem<object>(message.Payload, eventType: message.EventType));
    }

    private static async Task<SseItem<object>?> ConsumeHeartbeatAsync(
        Task<bool> timerTask,
        TimeProvider timeProvider) =>
        await timerTask.ConfigureAwait(false)
            ? CreateHeartbeat(timeProvider)
            : null;

    private static async ValueTask DisposeEnumeratorSafelyAsync(
        IAsyncEnumerator<UploadProgressStreamMessage> enumerator,
        CancellationTokenSource ownedCts,
        Task<bool>? moveNextTask)
    {
        // Cancel the stream and wait for any in-flight MoveNextAsync to settle before calling
        // DisposeAsync; disposing an async iterator while MoveNextAsync is still pending throws NotSupportedException.
        await ownedCts.CancelAsync().ConfigureAwait(false);
        if (moveNextTask is not null)
        {
            try
            {
                await moveNextTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected while shutting down the SSE stream.
            }
        }

        await enumerator.DisposeAsync().ConfigureAwait(false);
    }

    private static SseItem<object> CreateHeartbeat(TimeProvider timeProvider) =>
        new(
            new UploadNotificationHeartbeatEvent(timeProvider.GetUtcNow()),
            eventType: UploadNotificationEventNames.Heartbeat);

    private static void ValidateRegistrations(IServiceProvider serviceProvider)
    {
        if (serviceProvider.GetService<IServiceProviderIsService>() is { } services
            && !services.IsService(typeof(IUploadProgressStreamSubscriber)))
        {
            throw new InvalidOperationException(
                "SSE upload notification services are not registered. Call AddSseUploadNotifications().");
        }
    }
}
