namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Deletes quarantined objects best-effort (with bounded per-object timeouts) when jobs complete, fail, cancel, or expire.</summary>
public interface IQuarantineCleanupService
{
    Task DeleteBestEffortAsync(
        IUploadStorage quarantineStorage,
        IReadOnlyList<UploadJobFile> files,
        TimeSpan? perFileTimeout = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Default <see cref="IQuarantineCleanupService"/> implementation swallowing cleanup faults so the quarantine reaper can handle leftovers.</summary>
public sealed class DefaultQuarantineCleanupService(
    Action<Exception, UploadJobFile>? onDeleteError = null) : IQuarantineCleanupService
{
    public static DefaultQuarantineCleanupService Instance { get; } = new();

    public async Task DeleteBestEffortAsync(
        IUploadStorage quarantineStorage,
        IReadOnlyList<UploadJobFile> files,
        TimeSpan? perFileTimeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(quarantineStorage);
        ArgumentNullException.ThrowIfNull(files);

        var timeout = perFileTimeout is { } t && t > TimeSpan.Zero
            ? t
            : TimeSpan.FromSeconds(15);

        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(timeout);
                await quarantineStorage.DeleteAsync(file.QuarantineReceipt, cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException ||
                                       !cancellationToken.IsCancellationRequested)
            {
                onDeleteError?.Invoke(ex, file);
            }
        }
    }
}

/// <summary>Constructs and publishes <see cref="UploadDomainEvent"/> messages for <see cref="UploadJob"/> lifecycle transitions.</summary>
public interface IUploadJobEventNotifier
{
    ValueTask NotifyBestEffortAsync(
        UploadJob job,
        UploadEventType eventType,
        CancellationToken cancellationToken = default);
}

/// <summary>Default <see cref="IUploadJobEventNotifier"/> delegating to <see cref="IUploadEventPublisher"/>.</summary>
public sealed class DefaultUploadJobEventNotifier(
    IUploadEventPublisher? eventPublisher = null,
    TimeProvider? timeProvider = null,
    Action<Exception, UploadJob, UploadEventType>? onPublishError = null) : IUploadJobEventNotifier
{
    private readonly IUploadEventPublisher _eventPublisher = eventPublisher ?? NullUploadEventPublisher.Instance;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async ValueTask NotifyBestEffortAsync(
        UploadJob job,
        UploadEventType eventType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        var domainEvent = new UploadDomainEvent
        {
            EventId = Guid.NewGuid(),
            EventType = eventType,
            OccurredAtUtc = _timeProvider.GetUtcNow(),
            JobId = job.JobId,
            OwnerId = job.OwnerId,
            PipelineName = job.PipelineName,
            TargetName = job.DestinationTargetName,
            Files = job.Files,
            ErrorCode = job.ErrorCode,
            ErrorMessage = job.ErrorMessage,
        };

        try
        {
            await _eventPublisher.PublishAsync(domainEvent, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            onPublishError?.Invoke(ex, job, eventType);
        }
    }
}
