namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Determines how <see cref="CompositeUploadStorage"/> evaluates partial success and failure across multiple targets.</summary>
public enum UploadStorageWritePolicy
{
    /// <summary>Every configured storage target must confirm the write. Any failure triggers rollback of confirmed writes.</summary>
    AllMustSucceed,

    /// <summary>The primary storage target must confirm the write. Secondary failures are recorded on the receipt without failing the upload.</summary>
    PrimaryRequired,

    /// <summary>At least <see cref="CompositeUploadStorageOptions.MinimumSucceededTargets"/> targets must confirm the write; otherwise confirmed writes are rolled back.</summary>
    Quorum,
}

/// <summary>Named storage target participating in a <see cref="CompositeUploadStorage"/>.</summary>
public sealed record UploadStorageTarget(
    string Name,
    IUploadStorage Storage,
    bool IsPrimary = false);

/// <summary>Describes a non-fatal target failure observed under <see cref="UploadStorageWritePolicy.PrimaryRequired"/> or <see cref="UploadStorageWritePolicy.Quorum"/>.</summary>
public sealed record StorageTargetFailure(
    string TargetName,
    ValidatedUpload File,
    Exception Exception);

/// <summary>Options for <see cref="CompositeUploadStorage"/>.</summary>
public sealed class CompositeUploadStorageOptions
{
    /// <summary>Controls whether storage writes execute sequentially or in parallel. Defaults to <see cref="UploadExecutionMode.Sequential"/>.</summary>
    public UploadExecutionMode ExecutionMode { get; init; } = UploadExecutionMode.Sequential;

    /// <summary>Controls how partial target failures are handled. Defaults to <see cref="UploadStorageWritePolicy.AllMustSucceed"/>.</summary>
    public UploadStorageWritePolicy WritePolicy { get; init; } = UploadStorageWritePolicy.AllMustSucceed;

    /// <summary>
    /// Minimum number of storage targets that must confirm when <see cref="WritePolicy"/> is
    /// <see cref="UploadStorageWritePolicy.Quorum"/>. When null, defaults to a strict majority (<c>(count / 2) + 1</c>).
    /// </summary>
    public int? MinimumSucceededTargets { get; init; }

    /// <summary>Timeout applied to each compensating <see cref="IUploadStorage.DeleteAsync"/> call during rollback. Defaults to 15 seconds.</summary>
    public TimeSpan RollbackTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Optional callback invoked for each non-fatal target failure when the overall write policy still succeeds.</summary>
    public Action<StorageTargetFailure>? OnTargetFailure { get; init; }
}

/// <summary>
/// Stores validated uploads across multiple named <see cref="IUploadStorage"/> targets sequentially or in parallel,
/// reporting both per-store progress and aggregated average progress across all targets.
/// </summary>
public sealed class CompositeUploadStorage : IUploadStorage
{
    private readonly UploadStorageTarget[] _targets;
    private readonly Dictionary<string, IUploadStorage> _targetsByName;
    private readonly int _primaryIndex;
    private readonly UploadExecutionMode _executionMode;
    private readonly UploadStorageWritePolicy _writePolicy;
    private readonly int _requiredSuccessCount;
    private readonly TimeSpan _rollbackTimeout;
    private readonly Action<StorageTargetFailure>? _onTargetFailure;

    public CompositeUploadStorage(
        IEnumerable<UploadStorageTarget> targets,
        CompositeUploadStorageOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var list = targets as UploadStorageTarget[] ?? [.. targets];
        if (list.Length == 0)
        {
            throw new ArgumentException("Configure at least one storage target.", nameof(targets));
        }

        var byName = new Dictionary<string, IUploadStorage>(list.Length, StringComparer.Ordinal);
        var primaryIndex = -1;
        for (var i = 0; i < list.Length; i++)
        {
            var entry = list[i] ?? throw new ArgumentException(
                "Configured storage targets cannot contain null entries.",
                nameof(targets));
            ArgumentException.ThrowIfNullOrWhiteSpace(entry.Name);
            ArgumentNullException.ThrowIfNull(entry.Storage);
            if (!byName.TryAdd(entry.Name, entry.Storage))
            {
                throw new ArgumentException($"Duplicate storage target name '{entry.Name}'.", nameof(targets));
            }

            if (entry.IsPrimary)
            {
                if (primaryIndex >= 0)
                {
                    throw new ArgumentException(
                        "At most one storage target can be marked as primary.",
                        nameof(targets));
                }

                primaryIndex = i;
            }
        }

        var effectiveOptions = options ?? new CompositeUploadStorageOptions();
        if (!Enum.IsDefined(effectiveOptions.ExecutionMode))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Unsupported execution mode.");
        }

        if (!Enum.IsDefined(effectiveOptions.WritePolicy))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Unsupported write policy.");
        }

        if (effectiveOptions.RollbackTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "RollbackTimeout must be positive.");
        }

        int requiredCount;
        if (effectiveOptions.WritePolicy == UploadStorageWritePolicy.Quorum)
        {
            requiredCount = effectiveOptions.MinimumSucceededTargets ?? ((list.Length / 2) + 1);
            if (requiredCount < 1 || requiredCount > list.Length)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    $"MinimumSucceededTargets must be between 1 and {list.Length} for Quorum write policy.");
            }
        }
        else
        {
            if (effectiveOptions.MinimumSucceededTargets.HasValue)
            {
                ArgumentOutOfRangeException.ThrowIfNegativeOrZero(effectiveOptions.MinimumSucceededTargets.Value);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(
                    effectiveOptions.MinimumSucceededTargets.Value,
                    list.Length);
            }

            requiredCount = effectiveOptions.WritePolicy == UploadStorageWritePolicy.AllMustSucceed
                ? list.Length
                : 1;
        }

        _targets = list;
        _targetsByName = byName;
        _primaryIndex = primaryIndex >= 0 ? primaryIndex : 0;
        _executionMode = effectiveOptions.ExecutionMode;
        _writePolicy = effectiveOptions.WritePolicy;
        _requiredSuccessCount = requiredCount;
        _rollbackTimeout = effectiveOptions.RollbackTimeout;
        _onTargetFailure = effectiveOptions.OnTargetFailure;
    }

    public IReadOnlyList<UploadStorageTarget> Targets => _targets;

    public string PrimaryTargetName => _targets[_primaryIndex].Name;

    public UploadExecutionMode ExecutionMode => _executionMode;

    public UploadStorageWritePolicy WritePolicy => _writePolicy;

    public int RequiredSuccessCount => _requiredSuccessCount;

    /// <inheritdoc />
    public Task<StorageReceipt> StoreAsync(
        ValidatedUpload file,
        Stream source,
        CancellationToken cancellationToken) =>
        StoreCoreAsync(file, source, progress: null, cancellationToken);

    /// <inheritdoc />
    public Task<StorageReceipt> StoreAsync(
        ValidatedUpload file,
        Stream source,
        IProgress<long> progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return StoreCoreAsync(file, source, progress, cancellationToken);
    }

    /// <summary>
    /// Stores the file across all targets while reporting both aggregated average bytes and per-target progress updates.
    /// </summary>
    public Task<StorageReceipt> StoreAsync(
        ValidatedUpload file,
        Stream source,
        IProgress<long>? aggregatedProgress,
        IProgress<StorageTargetProgressUpdate>? targetProgress,
        CancellationToken cancellationToken)
    {
        IProgress<long>? combined = (aggregatedProgress, targetProgress) switch
        {
            (null, null) => null,
            (not null, null) => aggregatedProgress,
            _ => new DualProgressAdapter(aggregatedProgress, targetProgress),
        };
        return StoreCoreAsync(file, source, combined, cancellationToken);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(
        StorageReceipt receipt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        cancellationToken.ThrowIfCancellationRequested();

        var work = new List<(string Name, IUploadStorage Storage, StorageReceipt TargetReceipt)>(_targets.Length);
        if (receipt.Targets is { Count: > 0 } targetReceipts)
        {
            for (var i = 0; i < targetReceipts.Count; i++)
            {
                var item = targetReceipts[i];
                if (item.Succeeded && item.Receipt is not null &&
                    _targetsByName.TryGetValue(item.TargetName, out var storage))
                {
                    work.Add((item.TargetName, storage, item.Receipt));
                }
            }
        }
        else
        {
            for (var i = 0; i < _targets.Length; i++)
            {
                work.Add((_targets[i].Name, _targets[i].Storage, receipt));
            }
        }

        if (work.Count == 0)
        {
            return;
        }

        if (_executionMode == UploadExecutionMode.Parallel && work.Count > 1)
        {
            var tasks = new Task<Exception?>[work.Count];
            for (var i = 0; i < work.Count; i++)
            {
                var entry = work[i];
                tasks[i] = Task.Run(
                    async () =>
                    {
                        try
                        {
                            await entry.Storage.DeleteAsync(entry.TargetReceipt, cancellationToken)
                                .ConfigureAwait(false);
                            return null;
                        }
                        catch (Exception ex)
                        {
                            return (Exception)new IOException(
                                $"Could not delete upload '{entry.TargetReceipt.Id}' from storage target '{entry.Name}'.",
                                ex);
                        }
                    },
                    CancellationToken.None);
            }

            var results = await Task.WhenAll(tasks).ConfigureAwait(false);
            var errors = new List<Exception>();
            for (var i = 0; i < results.Length; i++)
            {
                if (results[i] is { } error)
                {
                    errors.Add(error);
                }
            }

            if (errors.Count > 0)
            {
                throw new AggregateException("Could not delete upload from one or more storage targets.", errors);
            }

            return;
        }

        List<Exception>? failures = null;
        for (var i = work.Count - 1; i >= 0; i--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = work[i];
            try
            {
                await entry.Storage.DeleteAsync(entry.TargetReceipt, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                (failures ??= []).Add(
                    new IOException(
                        $"Could not delete upload '{entry.TargetReceipt.Id}' from storage target '{entry.Name}'.",
                        ex));
            }
        }

        if (failures is not null)
        {
            throw new AggregateException("Could not delete upload from one or more storage targets.", failures);
        }
    }

    private async Task<StorageReceipt> StoreCoreAsync(
        ValidatedUpload file,
        Stream source,
        IProgress<long>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();

        if (_targets.Length > 1 && !source.CanSeek)
        {
            throw new ArgumentException(
                "Composite upload storage requires a seekable source stream when storing to multiple targets.",
                nameof(source));
        }

        var aggregator = progress is null ? null : new CompositeProgressAggregator(_targets, file.Length, progress);

        if (_targets.Length == 1)
        {
            return await StoreSingleTargetAsync(file, source, aggregator, cancellationToken).ConfigureAwait(false);
        }

        if (_executionMode == UploadExecutionMode.Parallel)
        {
            return await StoreParallelAsync(file, source, aggregator, cancellationToken).ConfigureAwait(false);
        }

        return await StoreSequentialAsync(file, source, aggregator, cancellationToken).ConfigureAwait(false);
    }

    private async Task<StorageReceipt> StoreSingleTargetAsync(
        ValidatedUpload file,
        Stream source,
        CompositeProgressAggregator? aggregator,
        CancellationToken cancellationToken)
    {
        var target = _targets[0];
        var targetProgress = aggregator?.StartTarget(0);
        try
        {
            var receipt = targetProgress is null
                ? await target.Storage.StoreAsync(file, source, cancellationToken).ConfigureAwait(false)
                : await target.Storage.StoreAsync(file, source, targetProgress, cancellationToken)
                    .ConfigureAwait(false);
            aggregator?.CompleteTarget(0);
            return receipt with
            {
                Targets = [new StorageTargetReceipt(target.Name, Succeeded: true, Receipt: receipt)],
            };
        }
        catch (Exception ex)
        {
            aggregator?.FailTarget(0, ex);
            throw;
        }
    }

    private async Task<StorageReceipt> StoreSequentialAsync(
        ValidatedUpload file,
        Stream source,
        CompositeProgressAggregator? aggregator,
        CancellationToken cancellationToken)
    {
        var origin = source.Position;
        var outcomes = new TargetOutcome[_targets.Length];
        var order = BuildSequentialOrder();
        var succeededCount = 0;
        var failedCount = 0;

        try
        {
            for (var step = 0; step < order.Length; step++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var index = order[step];
                var target = _targets[index];
                source.Position = origin;
                var targetProgress = aggregator?.StartTarget(index);
                try
                {
                    var receipt = targetProgress is null
                        ? await target.Storage.StoreAsync(file, source, cancellationToken).ConfigureAwait(false)
                        : await target.Storage.StoreAsync(file, source, targetProgress, cancellationToken)
                            .ConfigureAwait(false);
                    outcomes[index] = TargetOutcome.Success(receipt);
                    succeededCount++;
                    aggregator?.CompleteTarget(index);
                }
                catch (Exception ex)
                {
                    outcomes[index] = TargetOutcome.Failure(ex);
                    failedCount++;
                    aggregator?.FailTarget(index, ex);

                    if (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }

                    if (_writePolicy == UploadStorageWritePolicy.AllMustSucceed)
                    {
                        throw;
                    }

                    if (_writePolicy == UploadStorageWritePolicy.PrimaryRequired && index == _primaryIndex)
                    {
                        throw;
                    }

                    if (_writePolicy == UploadStorageWritePolicy.Quorum)
                    {
                        var remaining = order.Length - step - 1;
                        if (succeededCount + remaining < _requiredSuccessCount)
                        {
                            break;
                        }
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            EnsurePolicyMet(outcomes, succeededCount);
        }
        catch (Exception original)
        {
            await RollbackConfirmedAsync(outcomes, original).ConfigureAwait(false);
            throw;
        }
        finally
        {
            source.Position = origin;
        }

        NotifyNonFatalFailures(file, outcomes);
        return BuildCompositeReceipt(outcomes);
    }

    private async Task<StorageReceipt> StoreParallelAsync(
        ValidatedUpload file,
        Stream source,
        CompositeProgressAggregator? aggregator,
        CancellationToken cancellationToken)
    {
        var outcomes = new TargetOutcome[_targets.Length];
        var failedCount = 0;

        using (var views = ConcurrentStreamViews.Create(source, _targets.Length))
        using (var siblingCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            var tasks = new Task[_targets.Length];
            for (var i = 0; i < _targets.Length; i++)
            {
                var index = i;
                var target = _targets[index];
                var view = views.Views[index];
                tasks[index] = Task.Run(
                    async () =>
                    {
                        var targetProgress = aggregator?.StartTarget(index);
                        try
                        {
                            var receipt = targetProgress is null
                                ? await target.Storage.StoreAsync(file, view, siblingCts.Token).ConfigureAwait(false)
                                : await target.Storage.StoreAsync(file, view, targetProgress, siblingCts.Token)
                                    .ConfigureAwait(false);
                            outcomes[index] = TargetOutcome.Success(receipt);
                            aggregator?.CompleteTarget(index);
                        }
                        catch (Exception ex)
                        {
                            outcomes[index] = TargetOutcome.Failure(ex);
                            aggregator?.FailTarget(index, ex);
                            var totalFailed = Interlocked.Increment(ref failedCount);

                            var shouldCancelSiblings = _writePolicy switch
                            {
                                UploadStorageWritePolicy.AllMustSucceed => true,
                                UploadStorageWritePolicy.PrimaryRequired => index == _primaryIndex,
                                UploadStorageWritePolicy.Quorum =>
                                    _targets.Length - totalFailed < _requiredSuccessCount,
                                _ => true,
                            };

                            if (shouldCancelSiblings)
                            {
                                await siblingCts.CancelAsync().ConfigureAwait(false);
                            }
                        }
                    },
                    CancellationToken.None);
            }

            // Always await all tasks before disposing ConcurrentStreamViews so no target reads from a disposed view.
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        var succeededCount = 0;
        for (var i = 0; i < outcomes.Length; i++)
        {
            if (outcomes[i].Succeeded)
            {
                succeededCount++;
            }
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsurePolicyMet(outcomes, succeededCount);
        }
        catch (Exception original)
        {
            await RollbackConfirmedAsync(outcomes, original).ConfigureAwait(false);
            throw;
        }

        NotifyNonFatalFailures(file, outcomes);
        return BuildCompositeReceipt(outcomes);
    }

    private int[] BuildSequentialOrder()
    {
        var order = new int[_targets.Length];
        if (_writePolicy == UploadStorageWritePolicy.PrimaryRequired && _primaryIndex != 0)
        {
            order[0] = _primaryIndex;
            var pos = 1;
            for (var i = 0; i < _targets.Length; i++)
            {
                if (i != _primaryIndex)
                {
                    order[pos++] = i;
                }
            }

            return order;
        }

        for (var i = 0; i < _targets.Length; i++)
        {
            order[i] = i;
        }

        return order;
    }

    private void EnsurePolicyMet(
        TargetOutcome[] outcomes,
        int succeededCount)
    {
        var policyMet = _writePolicy switch
        {
            UploadStorageWritePolicy.AllMustSucceed => succeededCount == _targets.Length,
            UploadStorageWritePolicy.PrimaryRequired => outcomes[_primaryIndex].Succeeded,
            UploadStorageWritePolicy.Quorum => succeededCount >= _requiredSuccessCount,
            _ => false,
        };

        if (policyMet)
        {
            return;
        }

        if (_writePolicy == UploadStorageWritePolicy.PrimaryRequired &&
            outcomes[_primaryIndex].Exception is { } primaryError)
        {
            throw primaryError;
        }

        var errors = new List<Exception>();
        for (var i = 0; i < outcomes.Length; i++)
        {
            if (outcomes[i].Exception is { } ex)
            {
                errors.Add(ex);
            }
        }

        if (errors.Count == 1)
        {
            throw errors[0];
        }

        throw new AggregateException(
            $"Composite upload write policy '{_writePolicy}' was not satisfied ({succeededCount} of {_targets.Length} targets succeeded).",
            errors);
    }

    private async Task RollbackConfirmedAsync(
        TargetOutcome[] outcomes,
        Exception original)
    {
        List<Exception>? rollbackErrors = null;
        for (var i = outcomes.Length - 1; i >= 0; i--)
        {
            if (!outcomes[i].Succeeded || outcomes[i].Receipt is not { } receipt)
            {
                continue;
            }

            try
            {
                using var timeout = new CancellationTokenSource(_rollbackTimeout);
                await _targets[i].Storage.DeleteAsync(receipt, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                (rollbackErrors ??= [original]).Add(
                    new IOException(
                        $"Could not roll back confirmed upload '{receipt.Id}' on storage target '{_targets[i].Name}'.",
                        error));
            }
        }

        if (rollbackErrors is not null)
        {
            throw new AggregateException("Composite upload failed and rollback requires attention.", rollbackErrors);
        }
    }

    private void NotifyNonFatalFailures(
        ValidatedUpload file,
        TargetOutcome[] outcomes)
    {
        if (_onTargetFailure is null)
        {
            return;
        }

        for (var i = 0; i < outcomes.Length; i++)
        {
            if (!outcomes[i].Succeeded && outcomes[i].Exception is { } ex)
            {
                try
                {
                    _onTargetFailure(new StorageTargetFailure(_targets[i].Name, file, ex));
                }
                catch (Exception)
                {
                    // Telemetry callbacks must not fail an already committed upload.
                }
            }
        }
    }

    private StorageReceipt BuildCompositeReceipt(TargetOutcome[] outcomes)
    {
        var targetReceipts = new StorageTargetReceipt[_targets.Length];
        StorageReceipt? representative = null;

        if (outcomes[_primaryIndex].Succeeded)
        {
            representative = outcomes[_primaryIndex].Receipt;
        }

        for (var i = 0; i < _targets.Length; i++)
        {
            var outcome = outcomes[i];
            if (outcome.Succeeded && outcome.Receipt is not null)
            {
                representative ??= outcome.Receipt;
                targetReceipts[i] = new StorageTargetReceipt(
                    _targets[i].Name,
                    Succeeded: true,
                    Receipt: outcome.Receipt);
            }
            else
            {
                targetReceipts[i] = new StorageTargetReceipt(
                    _targets[i].Name,
                    Succeeded: false,
                    Receipt: null,
                    Error: outcome.Exception?.Message ?? "Target did not complete.");
            }
        }

        var effective = representative
                        ?? throw new InvalidOperationException(
                            "Composite upload completed without any confirmed target receipt.");

        return new StorageReceipt(effective.Id, effective.Version)
        {
            Targets = targetReceipts,
        };
    }

    private readonly record struct TargetOutcome(
        bool Succeeded,
        StorageReceipt? Receipt,
        Exception? Exception)
    {
        public static TargetOutcome Success(StorageReceipt receipt) => new(true, receipt, null);

        public static TargetOutcome Failure(Exception exception) => new(false, null, exception);
    }

    private sealed class DualProgressAdapter(
        IProgress<long>? aggregated,
        IProgress<StorageTargetProgressUpdate>? perTarget)
        : IStorageTargetProgress
    {
        public void Report(long value) => aggregated?.Report(value);

        public void ReportTarget(StorageTargetProgressUpdate update) => perTarget?.Report(update);
    }

    private sealed class CompositeProgressAggregator
    {
        private readonly UploadStorageTarget[] _targets;
        private readonly long _totalBytes;
        private readonly IProgress<long> _aggregated;
        private readonly IStorageTargetProgress? _targetSink;
        private readonly long[] _perTargetBytes;
        private readonly Lock _gate = new();
        private long _lastReportedAverage = -1;

        public CompositeProgressAggregator(
            UploadStorageTarget[] targets,
            long totalBytes,
            IProgress<long> progress)
        {
            _targets = targets;
            _totalBytes = totalBytes;
            _aggregated = progress;
            _targetSink = progress as IStorageTargetProgress;
            _perTargetBytes = new long[targets.Length];
        }

        public IProgress<long> StartTarget(int index)
        {
            long average;
            lock (_gate)
            {
                average = ComputeAverageLocked();
            }

            _targetSink?.ReportTarget(
                new StorageTargetProgressUpdate(
                    _targets[index].Name,
                    UploadStorageTargetStatus.InProgress,
                    Bytes: 0,
                    TotalBytes: _totalBytes,
                    AggregatedAverageBytes: average));

            return new TargetProgressReporter(this, index);
        }

        public void ReportTargetBytes(
            int index,
            long bytes)
        {
            long clamped;
            long average;
            bool reportAggregate;

            lock (_gate)
            {
                clamped = Math.Clamp(bytes, 0, _totalBytes);
                if (clamped <= _perTargetBytes[index])
                {
                    return;
                }

                _perTargetBytes[index] = clamped;
                average = ComputeAverageLocked();
                reportAggregate = average > _lastReportedAverage;
                if (reportAggregate)
                {
                    _lastReportedAverage = average;
                }
            }

            if (reportAggregate)
            {
                _aggregated.Report(average);
            }

            _targetSink?.ReportTarget(
                new StorageTargetProgressUpdate(
                    _targets[index].Name,
                    UploadStorageTargetStatus.InProgress,
                    Bytes: clamped,
                    TotalBytes: _totalBytes,
                    AggregatedAverageBytes: average));
        }

        public void CompleteTarget(int index)
        {
            long average;
            bool reportAggregate;

            lock (_gate)
            {
                _perTargetBytes[index] = _totalBytes;
                average = ComputeAverageLocked();
                reportAggregate = average > _lastReportedAverage;
                if (reportAggregate)
                {
                    _lastReportedAverage = average;
                }
            }

            if (reportAggregate)
            {
                _aggregated.Report(average);
            }

            _targetSink?.ReportTarget(
                new StorageTargetProgressUpdate(
                    _targets[index].Name,
                    UploadStorageTargetStatus.Completed,
                    Bytes: _totalBytes,
                    TotalBytes: _totalBytes,
                    AggregatedAverageBytes: average));
        }

        public void FailTarget(
            int index,
            Exception exception)
        {
            long current;
            long average;

            lock (_gate)
            {
                current = _perTargetBytes[index];
                average = ComputeAverageLocked();
            }

            _targetSink?.ReportTarget(
                new StorageTargetProgressUpdate(
                    _targets[index].Name,
                    UploadStorageTargetStatus.Failed,
                    Bytes: current,
                    TotalBytes: _totalBytes,
                    AggregatedAverageBytes: average,
                    Error: exception.Message));
        }

        private long ComputeAverageLocked()
        {
            Int128 sum = 0;
            for (var i = 0; i < _perTargetBytes.Length; i++)
            {
                sum += _perTargetBytes[i];
            }

            return (long)(sum / _perTargetBytes.Length);
        }

        private sealed class TargetProgressReporter(
            CompositeProgressAggregator owner,
            int index) : IProgress<long>
        {
            public void Report(long value) => owner.ReportTargetBytes(index, value);
        }
    }
}
