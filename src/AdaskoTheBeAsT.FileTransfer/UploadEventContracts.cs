namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Lifecycle domain events emitted by FileTransfer pipelines, async workers, and quarantine reapers.</summary>
public enum UploadEventType
{
    UploadAccepted,
    ScanCompleted,
    UploadPromoted,
    UploadRejected,
    UploadFailed,
    UploadCanceled,
    QuarantineExpired,
}

/// <summary>Structured domain event describing a state transition in an upload job or batch.</summary>
public sealed record UploadDomainEvent
{
    public required Guid EventId { get; init; }

    public required UploadEventType EventType { get; init; }

    public required DateTimeOffset OccurredAtUtc { get; init; }

    public required Guid JobId { get; init; }

    public required string OwnerId { get; init; }

    public required string PipelineName { get; init; }

    public required string TargetName { get; init; }

    public IReadOnlyList<UploadJobFile> Files { get; init; } = [];

    public string? ErrorCode { get; init; }

    public string? ErrorMessage { get; init; }
}

/// <summary>Publishes upload lifecycle domain events to an application bus or Layer 0 messaging broker.</summary>
public interface IUploadEventPublisher
{
    ValueTask PublishAsync(
        UploadDomainEvent domainEvent,
        CancellationToken cancellationToken = default);
}

/// <summary>Default no-op <see cref="IUploadEventPublisher"/> used when domain event publishing is not configured.</summary>
public sealed class NullUploadEventPublisher : IUploadEventPublisher
{
    public static NullUploadEventPublisher Instance { get; } = new();

    public ValueTask PublishAsync(
        UploadDomainEvent domainEvent,
        CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;
}
