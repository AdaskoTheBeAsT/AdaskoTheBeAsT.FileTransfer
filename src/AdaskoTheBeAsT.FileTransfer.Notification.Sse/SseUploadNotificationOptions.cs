using System.Text.Json.Serialization;

namespace AdaskoTheBeAsT.FileTransfer.Notification.Sse;

/// <summary>Configuration governing SSE stream buffering, connection caps, keepalive heartbeats, and stream lifetimes.</summary>
public sealed class SseUploadNotificationOptions
{
    public const int MaximumChannelCapacity = 16_384;
    public const int MaximumConnectionsPerUserLimit = 1024;

    /// <summary>Per-connection bounded channel capacity (oldest messages are dropped when full). Defaults to 128.</summary>
    public int ChannelCapacity { get; set; } = 128;

    /// <summary>Maximum concurrent SSE streams allowed per authenticated user. Defaults to 8.</summary>
    public int MaxConnectionsPerUser { get; set; } = 8;

    /// <summary>Maximum total concurrent SSE streams allowed across all users on this instance. Defaults to 4096.</summary>
    public int MaxTotalConnections { get; set; } = 4096;

    /// <summary>Interval between periodic keepalive heartbeat events. Set to <see langword="null"/> or <see cref="Timeout.InfiniteTimeSpan"/> to disable periodic heartbeats. Defaults to 15 seconds.</summary>
    public TimeSpan? HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Maximum duration an SSE connection stays open before closing gracefully. Defaults to 1 hour.</summary>
    public TimeSpan MaxConnectionDuration { get; set; } = TimeSpan.FromHours(1);

    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ChannelCapacity);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ChannelCapacity, MaximumChannelCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxConnectionsPerUser);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxConnectionsPerUser, MaximumConnectionsPerUserLimit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxTotalConnections);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxTotalConnections, MaxConnectionsPerUser);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(MaxConnectionDuration, TimeSpan.Zero);
        if (HeartbeatInterval is { } interval
            && interval != Timeout.InfiniteTimeSpan
            && interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(HeartbeatInterval),
                "HeartbeatInterval must be positive, null, or Timeout.InfiniteTimeSpan.");
        }
    }

    internal SseUploadNotificationOptions Clone() =>
        new()
        {
            ChannelCapacity = ChannelCapacity,
            MaxConnectionsPerUser = MaxConnectionsPerUser,
            MaxTotalConnections = MaxTotalConnections,
            HeartbeatInterval = HeartbeatInterval,
            MaxConnectionDuration = MaxConnectionDuration,
        };
}

/// <summary>Thrown when a user or server instance exceeds its configured concurrent SSE stream limit.</summary>
public sealed class SseConnectionLimitExceededException(
    string message,
    bool isGlobalLimit) : InvalidOperationException(message)
{
    public bool IsGlobalLimit { get; } = isGlobalLimit;
}

/// <summary>Keepalive heartbeat payload emitted on SSE streams to keep proxies and clients active.</summary>
public sealed record UploadNotificationHeartbeatEvent(
    [property: JsonPropertyName("timestampUtc")]
    DateTimeOffset TimestampUtc);
