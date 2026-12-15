using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.Storage.Abstractions;

namespace AdaskoTheBeAsT.FileTransfer.AsyncScan;

/// <summary>Outcome of applying a cloud <see cref="StorageObjectEvent"/> to a Mode 3 <see cref="UploadJob"/>.</summary>
public enum StorageEventHandlingStatus
{
    Ignored,
    RejectedOversized,
    Dispatched,
    QueueBusy,
}

/// <summary>
/// Domain handler reconciling cloud storage object-creation notifications against Mode 3 direct-upload jobs
/// (size enforcement, TOCTOU version pinning, quarantine cleanup on rejection, and polymorphic scan dispatch).
/// </summary>
public interface IStorageEventDirectUploadHandler
{
    Task<StorageEventHandlingStatus> HandleAsync(
        StorageObjectEvent storageEvent,
        CancellationToken cancellationToken = default);
}

/// <summary>Default <see cref="IStorageEventDirectUploadHandler"/> delegating storage resolution, cleanup, dispatch, and events to abstractions.</summary>
public sealed class DefaultStorageEventDirectUploadHandler(
    IUploadExecutionScopeFactory scopeFactory,
    IUploadJobStore jobStore,
    IUploadJobDispatcherSelector dispatcherSelector,
    IQuarantineCleanupService? quarantineCleanup = null,
    IUploadJobEventNotifier? eventNotifier = null,
    TimeProvider? timeProvider = null) : IStorageEventDirectUploadHandler
{
    private readonly IUploadExecutionScopeFactory _scopeFactory =
        scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));

    private readonly IUploadJobStore _jobStore = jobStore ?? throw new ArgumentNullException(nameof(jobStore));

    private readonly IUploadJobDispatcherSelector _dispatcherSelector =
        dispatcherSelector ?? throw new ArgumentNullException(nameof(dispatcherSelector));

    private readonly IQuarantineCleanupService _quarantineCleanup =
        quarantineCleanup ?? DefaultQuarantineCleanupService.Instance;

    private readonly IUploadJobEventNotifier _eventNotifier =
        eventNotifier ?? new DefaultUploadJobEventNotifier();

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<StorageEventHandlingStatus> HandleAsync(
        StorageObjectEvent storageEvent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storageEvent);

        var job = await _jobStore.FindByQuarantineObjectKeyAsync(storageEvent.ObjectKey, cancellationToken)
            .ConfigureAwait(false);
        if (job is null || job.Mode != UploadJobMode.DirectToCloud || job.Status != UploadJobStatus.PendingScan)
        {
            return StorageEventHandlingStatus.Ignored;
        }

        var now = _timeProvider.GetUtcNow();
        var exceededNegotiatedSize = false;
        var updated = await _jobStore.TryUpdateAsync(
            job.JobId,
            current => ApplyStorageEventToJob(current, storageEvent, now, out exceededNegotiatedSize),
            cancellationToken).ConfigureAwait(false);

        if (updated is null)
        {
            return StorageEventHandlingStatus.Ignored;
        }

        if (exceededNegotiatedSize)
        {
            await HandleOversizedUploadAsync(updated).ConfigureAwait(false);
            return StorageEventHandlingStatus.RejectedOversized;
        }

        try
        {
            await _dispatcherSelector.DispatchAsync(updated, cancellationToken).ConfigureAwait(false);
            return StorageEventHandlingStatus.Dispatched;
        }
        catch (UploadRejectedException ex) when (ex.Error == UploadError.Busy)
        {
            return StorageEventHandlingStatus.QueueBusy;
        }
    }

    private static UploadJob? ApplyStorageEventToJob(
        UploadJob current,
        StorageObjectEvent storageEvent,
        DateTimeOffset now,
        out bool exceededNegotiatedSize)
    {
        exceededNegotiatedSize = false;
        if (current.Status != UploadJobStatus.PendingScan || current.Files.Count == 0)
        {
            return null;
        }

        var nextFiles = new UploadJobFile[current.Files.Count];
        for (var i = 0; i < current.Files.Count; i++)
        {
            nextFiles[i] = ApplyStorageEventToFile(current.Files[i], storageEvent, ref exceededNegotiatedSize);
        }

        if (exceededNegotiatedSize)
        {
            return current with
            {
                Status = UploadJobStatus.Rejected,
                Files = nextFiles,
                UpdatedAtUtc = now,
                ErrorCode = nameof(UploadError.TooLarge),
                ErrorMessage = "Directly uploaded object exceeded negotiated maximum size.",
            };
        }

        return current with
        {
            Files = nextFiles,
            UpdatedAtUtc = now,
        };
    }

    private static UploadJobFile ApplyStorageEventToFile(
        UploadJobFile file,
        StorageObjectEvent storageEvent,
        ref bool exceededNegotiatedSize)
    {
        var matchesObject =
            string.Equals(file.QuarantineReceipt.Id, storageEvent.ObjectKey, StringComparison.Ordinal)
            || string.Equals(file.File.Key, storageEvent.ObjectKey, StringComparison.Ordinal);
        if (!matchesObject)
        {
            return file;
        }

        if (storageEvent.ContentLength.HasValue && storageEvent.ContentLength.Value > file.File.Length)
        {
            exceededNegotiatedSize = true;
        }

        var updatedLength = storageEvent.ContentLength is > 0
            ? storageEvent.ContentLength.Value
            : file.File.Length;

        return file with
        {
            File = file.File with { Length = updatedLength },
            QuarantineReceipt = !string.IsNullOrWhiteSpace(storageEvent.VersionId)
                ? file.QuarantineReceipt with { Version = storageEvent.VersionId }
                : file.QuarantineReceipt,
        };
    }

    private async Task HandleOversizedUploadAsync(UploadJob updated)
    {
        using var scope = _scopeFactory.CreateScope();
        if (scope.GetUploadStorageOrDefault(updated.QuarantineTargetName) is { } quarantineStorage)
        {
            await _quarantineCleanup.DeleteBestEffortAsync(
                quarantineStorage,
                updated.Files,
                cancellationToken: CancellationToken.None).ConfigureAwait(false);
        }

        await _eventNotifier.NotifyBestEffortAsync(updated, UploadEventType.UploadRejected, CancellationToken.None)
            .ConfigureAwait(false);
    }
}
