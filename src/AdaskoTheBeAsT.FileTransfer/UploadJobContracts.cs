using System.Collections.Concurrent;

namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Lifecycle state of an asynchronous upload job across Modes 2A, 2B, and 3.</summary>
public enum UploadJobStatus
{
    PendingScan,
    Scanning,
    Promoting,
    Completed,
    Rejected,
    Failed,
    Canceled,
    Expired,
}

/// <summary>Execution topology for an asynchronous upload job.</summary>
public enum UploadJobMode
{
    /// <summary>Mode 2A: in-process preliminary-store worker scanning from quarantine and promoting to destination.</summary>
    DeferredWorker,

    /// <summary>Mode 2B: external multi-cloud async scanner worker (such as FileScan.Worker) returning verdicts via broker or webhook.</summary>
    CloudAsync,

    /// <summary>Mode 3: client uploads directly to quarantine via presigned URL; cloud events or completion confirm trigger scanning and promotion.</summary>
    DirectToCloud,
}

/// <summary>How clean quarantined objects are made available in the final destination.</summary>
public enum UploadPromotionMode
{
    /// <summary>Copy from quarantine to destination (server-side copy when supported, stream fallback otherwise) and delete quarantine object.</summary>
    CopyAndDelete,

    /// <summary>Leave object in place and stamp verified clean tags via <c>IObjectTagStorage</c> using version pinning.</summary>
    TagInPlace,
}

/// <summary>Per-file state tracked inside an asynchronous <see cref="UploadJob"/>.</summary>
public sealed record UploadJobFile(
    ValidatedUpload File,
    StorageReceipt QuarantineReceipt,
    StorageReceipt? DestinationReceipt = null,
    ScanVerdict? Verdict = null,
    string? ScannerDetail = null,
    IReadOnlyDictionary<string, ScanVerdict>? EngineVerdicts = null);

/// <summary>Persistent state record for an asynchronous upload batch.</summary>
public sealed record UploadJob
{
    public required Guid JobId { get; init; }

    /// <summary>Authenticated owner principal identifier used to enforce strict IDOR protection on status and cancel endpoints.</summary>
    public required string OwnerId { get; init; }

    public required UploadJobMode Mode { get; init; }

    public required UploadJobStatus Status { get; init; }

    public required string PipelineName { get; init; }

    public required string QuarantineTargetName { get; init; }

    public required string DestinationTargetName { get; init; }

    public required IReadOnlyList<UploadJobFile> Files { get; init; }

    public IReadOnlyList<UploadField> Fields { get; init; } = [];

    public required DateTimeOffset CreatedAtUtc { get; init; }

    public required DateTimeOffset UpdatedAtUtc { get; init; }

    public DateTimeOffset? ExpiresAtUtc { get; init; }

    public string? ErrorCode { get; init; }

    public string? ErrorMessage { get; init; }

    /// <summary>
    /// Number of distinct scanning engines that must return <see cref="ScanVerdict.Clean"/> per file before promoting.
    /// Defaults to <c>1</c> (Topology A composite worker or single engine); set higher for Topology B/C independent engine workers.
    /// </summary>
    public int ExpectedEngineCount { get; init; } = 1;

    /// <summary>Promotion mechanism used once all files pass scanning. Defaults to <see cref="UploadPromotionMode.CopyAndDelete"/>.</summary>
    public UploadPromotionMode PromotionMode { get; init; } = UploadPromotionMode.CopyAndDelete;

    public bool IsTerminal => Status is UploadJobStatus.Completed
        or UploadJobStatus.Rejected
        or UploadJobStatus.Failed
        or UploadJobStatus.Canceled
        or UploadJobStatus.Expired;
}

/// <summary>Read-only lookup contract for asynchronous upload jobs (ISP slice used by status endpoints).</summary>
public interface IUploadJobReader
{
    ValueTask<UploadJob?> GetAsync(
        Guid jobId,
        CancellationToken cancellationToken = default);
}

/// <summary>Write and optimistic compare-and-swap mutation contract for asynchronous upload jobs.</summary>
public interface IUploadJobWriter
{
    ValueTask CreateAsync(
        UploadJob job,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically replaces the job only if its current persisted <see cref="UploadJob.Status"/> equals
    /// <paramref name="expectedStatus"/>. Returns <see langword="false"/> on conflict or missing job.
    /// </summary>
    ValueTask<bool> TryTransitionAsync(
        Guid jobId,
        UploadJobStatus expectedStatus,
        UploadJob updated,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically updates an existing job while it is in any non-terminal state (for example accumulating multi-engine verdicts).
    /// </summary>
    ValueTask<UploadJob?> TryUpdateAsync(
        Guid jobId,
        Func<UploadJob, UploadJob?> transform,
        CancellationToken cancellationToken = default);

    ValueTask<bool> DeleteAsync(
        Guid jobId,
        CancellationToken cancellationToken = default);
}

/// <summary>Query contract supporting Mode 2A recovery, quarantine expiration reaping, and Mode 3 object-key correlation.</summary>
public interface IUploadJobQueryStore
{
    ValueTask<IReadOnlyList<UploadJob>> ListByStatusAsync(
        UploadJobStatus status,
        int limit = 100,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<UploadJob>> ListExpiredAsync(
        DateTimeOffset cutoffUtc,
        int limit = 100,
        CancellationToken cancellationToken = default);

    /// <summary>Looks up a non-terminal job containing a quarantined object matching <paramref name="objectKey"/> (used by Mode 3 storage event triggers).</summary>
    ValueTask<UploadJob?> FindByQuarantineObjectKeyAsync(
        string objectKey,
        CancellationToken cancellationToken = default);
}

/// <summary>Composite persistence abstraction for asynchronous upload jobs combining read, CAS write, and query roles.</summary>
public interface IUploadJobStore : IUploadJobReader, IUploadJobWriter, IUploadJobQueryStore;

/// <summary>Thread-safe in-memory <see cref="IUploadJobStore"/> implementation for single-instance hosts and testing.</summary>
public sealed class InMemoryUploadJobStore : IUploadJobStore
{
    private readonly ConcurrentDictionary<Guid, JobSlot> _jobs = new();

    public ValueTask CreateAsync(
        UploadJob job,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(job);
        if (!_jobs.TryAdd(job.JobId, new JobSlot(job)))
        {
            throw new InvalidOperationException($"Upload job '{job.JobId}' already exists.");
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<UploadJob?> GetAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_jobs.TryGetValue(jobId, out var slot))
        {
            return ValueTask.FromResult<UploadJob?>(null);
        }

        lock (slot.Gate)
        {
            return ValueTask.FromResult<UploadJob?>(slot.Job);
        }
    }

    public ValueTask<bool> TryTransitionAsync(
        Guid jobId,
        UploadJobStatus expectedStatus,
        UploadJob updated,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(updated);
        if (!_jobs.TryGetValue(jobId, out var slot))
        {
            return ValueTask.FromResult(false);
        }

        lock (slot.Gate)
        {
            if (slot.Job.Status != expectedStatus)
            {
                return ValueTask.FromResult(false);
            }

            slot.Job = updated;
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<UploadJob?> TryUpdateAsync(
        Guid jobId,
        Func<UploadJob, UploadJob?> transform,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(transform);
        if (!_jobs.TryGetValue(jobId, out var slot))
        {
            return ValueTask.FromResult<UploadJob?>(null);
        }

        lock (slot.Gate)
        {
            var next = transform(slot.Job);
            if (next is null)
            {
                return ValueTask.FromResult<UploadJob?>(null);
            }

            slot.Job = next;
            return ValueTask.FromResult<UploadJob?>(next);
        }
    }

    public ValueTask<IReadOnlyList<UploadJob>> ListByStatusAsync(
        UploadJobStatus status,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        var matches = new List<UploadJob>();
        foreach (var slot in _jobs.Select(static pair => pair.Value))
        {
            UploadJob snapshot;
            lock (slot.Gate)
            {
                snapshot = slot.Job;
            }

            if (snapshot.Status == status)
            {
                matches.Add(snapshot);
                if (matches.Count >= limit)
                {
                    break;
                }
            }
        }

        return ValueTask.FromResult<IReadOnlyList<UploadJob>>(matches);
    }

    public ValueTask<IReadOnlyList<UploadJob>> ListExpiredAsync(
        DateTimeOffset cutoffUtc,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        var matches = new List<UploadJob>();
        foreach (var slot in _jobs.Select(static pair => pair.Value))
        {
            UploadJob snapshot;
            lock (slot.Gate)
            {
                snapshot = slot.Job;
            }

            if (!snapshot.IsTerminal
                && snapshot.ExpiresAtUtc.HasValue
                && snapshot.ExpiresAtUtc.Value <= cutoffUtc)
            {
                matches.Add(snapshot);
                if (matches.Count >= limit)
                {
                    break;
                }
            }
        }

        return ValueTask.FromResult<IReadOnlyList<UploadJob>>(matches);
    }

    public ValueTask<UploadJob?> FindByQuarantineObjectKeyAsync(
        string objectKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(objectKey);
        var trimmed = objectKey.Trim();

        foreach (var slot in _jobs.Select(static pair => pair.Value))
        {
            UploadJob snapshot;
            lock (slot.Gate)
            {
                snapshot = slot.Job;
            }

            if (snapshot.IsTerminal)
            {
                continue;
            }

            for (var i = 0; i < snapshot.Files.Count; i++)
            {
                var file = snapshot.Files[i];
                if (string.Equals(file.QuarantineReceipt.Id, trimmed, StringComparison.Ordinal)
                    || string.Equals(file.File.Key, trimmed, StringComparison.Ordinal))
                {
                    return ValueTask.FromResult<UploadJob?>(snapshot);
                }
            }
        }

        return ValueTask.FromResult<UploadJob?>(null);
    }

    public ValueTask<bool> DeleteAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_jobs.TryRemove(jobId, out _));
    }

    private sealed class JobSlot(UploadJob initial)
    {
        public Lock Gate { get; } = new();
        public UploadJob Job { get; set; } = initial;
    }
}
