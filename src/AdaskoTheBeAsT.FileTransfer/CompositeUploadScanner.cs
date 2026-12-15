using System.Diagnostics;

namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Options for <see cref="CompositeUploadScanner"/>.</summary>
public sealed class CompositeUploadScannerOptions
{
    /// <summary>Controls whether scanners run sequentially or in parallel. Defaults to <see cref="UploadExecutionMode.Sequential"/>.</summary>
    public UploadExecutionMode ExecutionMode { get; init; } = UploadExecutionMode.Sequential;

    /// <summary>
    /// When <see langword="true"/> in parallel mode, cancels remaining scanners as soon as any scanner returns a non-clean verdict.
    /// When <see langword="false"/>, immediately cancels remaining scanners on <see cref="ScanVerdict.Infected"/>,
    /// while allowing other scanners to finish on <see cref="ScanVerdict.Incomplete"/> or <see cref="ScanVerdict.Unavailable"/>
    /// so a true <see cref="ScanVerdict.Infected"/> verdict is not masked. Defaults to <see langword="false"/>.
    /// </summary>
    public bool CancelOnFirstNonClean { get; init; }
}

/// <summary>
/// Combines multiple <see cref="IUploadScanner"/> instances sequentially or in parallel.
/// Every configured scanner must return <see cref="ScanVerdict.Clean"/> for the combined verdict to be clean.
/// Supports zero-copy staged scanning via <see cref="IStagedUploadScanner"/> and structured findings aggregation
/// via <see cref="IDetailedUploadScanner"/>.
/// </summary>
public sealed class CompositeUploadScanner : IStagedUploadScanner, IDetailedUploadScanner
{
    private const string CompositeScannerName = "composite";

    private readonly IUploadScanner[] _scanners;
    private readonly UploadExecutionMode _executionMode;
    private readonly bool _cancelOnFirstNonClean;

    public CompositeUploadScanner(
        IEnumerable<IUploadScanner> scanners,
        CompositeUploadScannerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(scanners);
        var list = scanners as IUploadScanner[] ?? [.. scanners];
        if (list.Length == 0)
        {
            throw new ArgumentException("Configure at least one malware scanner.", nameof(scanners));
        }

        if (Array.Exists(list, static scanner => scanner is null))
        {
            throw new ArgumentException("Configured malware scanners cannot contain null entries.", nameof(scanners));
        }

        var effectiveOptions = options ?? new CompositeUploadScannerOptions();
        if (!Enum.IsDefined(effectiveOptions.ExecutionMode))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Unsupported execution mode.");
        }

        var minMaximum = long.MaxValue;
        for (var i = 0; i < list.Length; i++)
        {
            var limit = list[i].MaximumFileBytes;
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
            if (limit < minMaximum)
            {
                minMaximum = limit;
            }
        }

        _scanners = list;
        _executionMode = effectiveOptions.ExecutionMode;
        _cancelOnFirstNonClean = effectiveOptions.CancelOnFirstNonClean;
        MaximumFileBytes = minMaximum;
    }

    public long MaximumFileBytes { get; }

    public IReadOnlyList<IUploadScanner> Scanners => _scanners;

    public UploadExecutionMode ExecutionMode => _executionMode;

    /// <inheritdoc />
    public async Task<ScanVerdict> ScanAsync(
        Stream source,
        long length,
        CancellationToken cancellationToken) =>
        (await ScanDetailedAsync(source, length, cancellationToken).ConfigureAwait(false)).Verdict;

    /// <inheritdoc />
    public async Task<UploadScanResult> ScanDetailedAsync(
        Stream source,
        long length,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(source);
        var started = Stopwatch.GetTimestamp();
        if (length <= 0 || length > MaximumFileBytes)
        {
            return new UploadScanResult(
                ScanVerdict.Incomplete,
                CompositeScannerName,
                0,
                Duration: Stopwatch.GetElapsedTime(started),
                ErrorMessage: "Payload length is out of allowed scanner bounds.");
        }

        if (_scanners.Length == 1)
        {
            return await ScanSingleStreamDetailedAsync(_scanners[0], source, length, cancellationToken)
                .ConfigureAwait(false);
        }

        if (!source.CanSeek)
        {
            throw new ArgumentException(
                "Composite scanning with multiple scanners requires a seekable stream.",
                nameof(source));
        }

        if (_executionMode == UploadExecutionMode.Parallel)
        {
            return await ScanParallelDetailedAsync(source, length, started, cancellationToken).ConfigureAwait(false);
        }

        return await ScanSequentialDetailedAsync(source, length, started, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ScanVerdict> ScanStagedFileAsync(
        StagedScanFile file,
        CancellationToken cancellationToken) =>
        (await ScanStagedFileDetailedAsync(file, cancellationToken).ConfigureAwait(false)).Verdict;

    /// <inheritdoc />
    public async Task<UploadScanResult> ScanStagedFileDetailedAsync(
        StagedScanFile file,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(file);
        var started = Stopwatch.GetTimestamp();
        if (file.Length <= 0 || file.Length > MaximumFileBytes)
        {
            return new UploadScanResult(
                ScanVerdict.Incomplete,
                CompositeScannerName,
                0,
                Duration: Stopwatch.GetElapsedTime(started),
                ErrorMessage: "Payload length is out of allowed scanner bounds.");
        }

        if (_scanners.Length == 1)
        {
            return await ScanSingleStagedDetailedAsync(_scanners[0], file, cancellationToken).ConfigureAwait(false);
        }

        if (_executionMode == UploadExecutionMode.Parallel)
        {
            return await ScanStagedParallelDetailedAsync(file, started, cancellationToken).ConfigureAwait(false);
        }

        var results = new List<UploadScanResult>(_scanners.Length);
        for (var i = 0; i < _scanners.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await ScanSingleStagedDetailedAsync(_scanners[i], file, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(result);
            if (result.Verdict != ScanVerdict.Clean)
            {
                return CombineResults(results, file.Length, Stopwatch.GetElapsedTime(started));
            }
        }

        return CombineResults(results, file.Length, Stopwatch.GetElapsedTime(started));
    }

    private static async Task<UploadScanResult> ScanSingleStreamDetailedAsync(
        IUploadScanner scanner,
        Stream source,
        long length,
        CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        if (scanner is IDetailedUploadScanner detailedScanner)
        {
            return await detailedScanner.ScanDetailedAsync(source, length, cancellationToken).ConfigureAwait(false);
        }

        var verdict = await scanner.ScanAsync(source, length, cancellationToken).ConfigureAwait(false);
        return CreateSyntheticResult(scanner, verdict, length, Stopwatch.GetElapsedTime(started));
    }

    private static async Task<UploadScanResult> ScanSingleStagedDetailedAsync(
        IUploadScanner scanner,
        StagedScanFile file,
        CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        if (scanner is IDetailedUploadScanner detailedScanner)
        {
            return await detailedScanner.ScanStagedFileDetailedAsync(file, cancellationToken).ConfigureAwait(false);
        }

        if (scanner is IStagedUploadScanner stagedScanner)
        {
            var stagedVerdict = await stagedScanner.ScanStagedFileAsync(file, cancellationToken).ConfigureAwait(false);
            return CreateSyntheticResult(scanner, stagedVerdict, file.Length, Stopwatch.GetElapsedTime(started));
        }

        await using var stream = new FileStream(
            file.FullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var streamVerdict = await scanner.ScanAsync(stream, file.Length, cancellationToken).ConfigureAwait(false);
        return CreateSyntheticResult(scanner, streamVerdict, file.Length, Stopwatch.GetElapsedTime(started));
    }

    private static UploadScanResult CreateSyntheticResult(
        IUploadScanner scanner,
        ScanVerdict verdict,
        long length,
        TimeSpan duration)
    {
        var name = scanner.GetType().Name;
        var scannedBytes = verdict == ScanVerdict.Clean ? length : 0;
        return new UploadScanResult(
            verdict,
            name,
            scannedBytes,
            Engines: [new UploadScanEngineOutcome(name, verdict, scannedBytes, Duration: duration)],
            Duration: duration);
    }

    private async Task<UploadScanResult> ScanStagedParallelDetailedAsync(
        StagedScanFile file,
        long started,
        CancellationToken cancellationToken)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tasks = new Task<UploadScanResult?>[_scanners.Length];

        for (var i = 0; i < _scanners.Length; i++)
        {
            var scanner = _scanners[i];
            tasks[i] = Task.Run(
                async () =>
                {
                    try
                    {
                        var result = await ScanSingleStagedDetailedAsync(scanner, file, linkedCts.Token)
                            .ConfigureAwait(false);
                        if (result.Verdict == ScanVerdict.Infected
                            || (_cancelOnFirstNonClean && result.Verdict != ScanVerdict.Clean))
                        {
                            await linkedCts.CancelAsync().ConfigureAwait(false);
                        }

                        return (UploadScanResult?)result;
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested &&
                                                             linkedCts.IsCancellationRequested)
                    {
                        return null;
                    }
                },
                CancellationToken.None);
        }

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return CombineResults(results, file.Length, Stopwatch.GetElapsedTime(started));
    }

    private async Task<UploadScanResult> ScanSequentialDetailedAsync(
        Stream source,
        long length,
        long started,
        CancellationToken cancellationToken)
    {
        var origin = source.Position;
        var results = new List<UploadScanResult>(_scanners.Length);
        try
        {
            for (var i = 0; i < _scanners.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                source.Position = origin;
                var result = await ScanSingleStreamDetailedAsync(_scanners[i], source, length, cancellationToken)
                    .ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                results.Add(result);
                if (result.Verdict != ScanVerdict.Clean)
                {
                    return CombineResults(results, length, Stopwatch.GetElapsedTime(started));
                }
            }

            return CombineResults(results, length, Stopwatch.GetElapsedTime(started));
        }
        finally
        {
            source.Position = origin;
        }
    }

    private async Task<UploadScanResult> ScanParallelDetailedAsync(
        Stream source,
        long length,
        long started,
        CancellationToken cancellationToken)
    {
        using var views = ConcurrentStreamViews.Create(source, _scanners.Length);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tasks = new Task<UploadScanResult?>[_scanners.Length];

        for (var i = 0; i < _scanners.Length; i++)
        {
            var scanner = _scanners[i];
            var view = views.Views[i];
            tasks[i] = Task.Run(
                async () =>
                {
                    try
                    {
                        var result = await ScanSingleStreamDetailedAsync(scanner, view, length, linkedCts.Token)
                            .ConfigureAwait(false);
                        if (result.Verdict == ScanVerdict.Infected
                            || (_cancelOnFirstNonClean && result.Verdict != ScanVerdict.Clean))
                        {
                            await linkedCts.CancelAsync().ConfigureAwait(false);
                        }

                        return (UploadScanResult?)result;
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested &&
                                                             linkedCts.IsCancellationRequested)
                    {
                        // Sibling scanner already triggered a definitive short-circuit.
                        return null;
                    }
                },
                CancellationToken.None);
        }

        // Wait for every task to settle before disposing ConcurrentStreamViews so no scanner reads after disposal.
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return CombineResults(results, length, Stopwatch.GetElapsedTime(started));
    }

    private static UploadScanResult CombineResults(
        IReadOnlyList<UploadScanResult?> results,
        long expectedLength,
        TimeSpan duration)
    {
        var hasInfected = false;
        var hasIncomplete = false;
        var hasUnavailable = false;
        var findings = new List<UploadScanFinding>();
        var engines = new List<UploadScanEngineOutcome>();
        string? firstError = null;

        for (var i = 0; i < results.Count; i++)
        {
            var item = results[i];
            if (item is null)
            {
                continue;
            }

            RecordVerdictFlags(item.Verdict, ref hasInfected, ref hasIncomplete, ref hasUnavailable);

            if (firstError is null && !string.IsNullOrWhiteSpace(item.ErrorMessage))
            {
                firstError = item.ErrorMessage;
            }

            var itemFindings = item.EffectiveFindings;
            findings.AddRange(itemFindings);
            AppendEngineOutcomes(item, itemFindings, engines);
        }

        var combinedVerdict = SelectCombinedVerdict(hasInfected, hasIncomplete, hasUnavailable);

        return new UploadScanResult(
            combinedVerdict,
            CompositeScannerName,
            combinedVerdict == ScanVerdict.Clean ? expectedLength : 0,
            Findings: findings.Count > 0 ? findings : null,
            Engines: engines.Count > 0 ? engines : null,
            Duration: duration,
            ErrorMessage: firstError);
    }

    private static void RecordVerdictFlags(
        ScanVerdict verdict,
        ref bool hasInfected,
        ref bool hasIncomplete,
        ref bool hasUnavailable)
    {
        switch (verdict)
        {
            case ScanVerdict.Infected:
                hasInfected = true;
                break;
            case ScanVerdict.Incomplete:
                hasIncomplete = true;
                break;
            case ScanVerdict.Unavailable:
                hasUnavailable = true;
                break;
        }
    }

    private static void AppendEngineOutcomes(
        UploadScanResult item,
        IReadOnlyList<UploadScanFinding> itemFindings,
        List<UploadScanEngineOutcome> engines)
    {
        var itemEngines = item.EffectiveEngines;
        if (itemEngines.Count > 0)
        {
            engines.AddRange(itemEngines);
            return;
        }

        engines.Add(
            new UploadScanEngineOutcome(
                item.ScannerName,
                item.Verdict,
                item.ScannedBytes,
                RulesOrDatabaseVersion: item.RulesOrDatabaseVersion,
                Findings: itemFindings.Count > 0 ? itemFindings : null,
                Duration: item.Duration,
                ErrorMessage: item.ErrorMessage));
    }

    private static ScanVerdict SelectCombinedVerdict(
        bool hasInfected,
        bool hasIncomplete,
        bool hasUnavailable)
    {
        if (hasInfected)
        {
            return ScanVerdict.Infected;
        }

        if (hasIncomplete)
        {
            return ScanVerdict.Incomplete;
        }

        if (hasUnavailable)
        {
            return ScanVerdict.Unavailable;
        }

        return ScanVerdict.Clean;
    }
}
