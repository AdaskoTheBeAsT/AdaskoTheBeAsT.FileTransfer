using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace AdaskoTheBeAsT.FileTransfer.Notification.Sse;

/// <summary>
/// Single-instance, bounded-memory implementation of <see cref="IUploadProgressStreamPublisher"/> and
/// <see cref="IUploadProgressStreamSubscriber"/> keyed strictly by authenticated <c>userId</c>.
/// </summary>
public sealed class InMemoryUploadProgressStreamBroker :
    IUploadProgressStreamPublisher,
    IUploadProgressStreamSubscriber
{
    private readonly SseUploadNotificationOptions _options;
    private readonly Lock _gate = new();

    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, SseSubscription>> _users =
        new(StringComparer.Ordinal);

    private int _totalConnections;

    public InMemoryUploadProgressStreamBroker(SseUploadNotificationOptions? options = null)
    {
        var effective = (options ?? new SseUploadNotificationOptions()).Clone();
        effective.Validate();
        _options = effective;
    }

    /// <summary>Total number of currently active SSE stream subscriptions on this broker instance.</summary>
    public int ActiveConnectionCount => Volatile.Read(ref _totalConnections);

    /// <summary>Number of currently active SSE stream subscriptions for <paramref name="userId"/>.</summary>
    public int GetUserConnectionCount(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return _users.TryGetValue(userId, out var subscriptions) ? subscriptions.Count : 0;
    }

    public ValueTask PublishAsync(
        string userId,
        UploadProgressStreamMessage message,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(message);

        if (!_users.TryGetValue(userId, out var subscriptions) || subscriptions.IsEmpty)
        {
            return ValueTask.CompletedTask;
        }

        foreach (var subscription in subscriptions.Values)
        {
            if (subscription.OperationId is null || subscription.OperationId.Value == message.OperationId)
            {
                subscription.Channel.Writer.TryWrite(message);
            }
        }

        return ValueTask.CompletedTask;
    }

    public IAsyncEnumerable<UploadProgressStreamMessage> SubscribeAsync(
        string userId,
        Guid? operationId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        if (operationId.HasValue && operationId.Value == Guid.Empty)
        {
            throw new ArgumentException("OperationId cannot be Guid.Empty.", nameof(operationId));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var subscription = AcquireSubscription(userId, operationId);
        var registration = cancellationToken.Register(
            static state =>
            {
                var (broker, sub) = ((InMemoryUploadProgressStreamBroker, SseSubscription))state!;
                broker.ReleaseSubscription(sub);
            },
            (this, subscription));

        return ReadLoopAsync(subscription, registration, cancellationToken);
    }

    private SseSubscription AcquireSubscription(
        string userId,
        Guid? operationId)
    {
        var channel = Channel.CreateBounded<UploadProgressStreamMessage>(
            new BoundedChannelOptions(_options.ChannelCapacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
            });
        var subscription = new SseSubscription(Guid.NewGuid(), userId, operationId, channel);

        lock (_gate)
        {
            if (_totalConnections >= _options.MaxTotalConnections)
            {
                throw new SseConnectionLimitExceededException(
                    $"Maximum total SSE connections ({_options.MaxTotalConnections}) exceeded.",
                    isGlobalLimit: true);
            }

            var userSubscriptions = _users.GetOrAdd(
                userId,
                static _ => new ConcurrentDictionary<Guid, SseSubscription>());

            if (userSubscriptions.Count >= _options.MaxConnectionsPerUser)
            {
                throw new SseConnectionLimitExceededException(
                    $"Maximum SSE connections per user ({_options.MaxConnectionsPerUser}) exceeded.",
                    isGlobalLimit: false);
            }

            userSubscriptions[subscription.SubscriptionId] = subscription;
            _totalConnections++;
        }

        return subscription;
    }

    private void ReleaseSubscription(SseSubscription subscription)
    {
        if (!subscription.TryMarkReleased())
        {
            return;
        }

        lock (_gate)
        {
            if (_users.TryGetValue(subscription.UserId, out var userSubscriptions)
                && userSubscriptions.TryRemove(subscription.SubscriptionId, out _))
            {
                _totalConnections = Math.Max(0, _totalConnections - 1);
                if (userSubscriptions.IsEmpty)
                {
                    _users.TryRemove(subscription.UserId, out _);
                }
            }
        }

        subscription.Channel.Writer.TryComplete();
    }

    private async IAsyncEnumerable<UploadProgressStreamMessage> ReadLoopAsync(
        SseSubscription subscription,
        CancellationTokenRegistration registration,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        try
        {
            var reader = subscription.Channel.Reader;
            while (await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                while (reader.TryRead(out var message))
                {
                    yield return message;
                }
            }
        }
        finally
        {
            await registration.DisposeAsync().ConfigureAwait(false);
            ReleaseSubscription(subscription);
        }
    }

    private sealed class SseSubscription(
        Guid subscriptionId,
        string userId,
        Guid? operationId,
        Channel<UploadProgressStreamMessage> channel)
    {
        private int _released;

        public Guid SubscriptionId { get; } = subscriptionId;

        public string UserId { get; } = userId;

        public Guid? OperationId { get; } = operationId;

        public Channel<UploadProgressStreamMessage> Channel { get; } = channel;

        public bool TryMarkReleased() => Interlocked.Exchange(ref _released, 1) == 0;
    }
}
