using System.Buffers;

namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Controls how results from multiple <see cref="IUploadMimeDetector"/> instances are combined.</summary>
public enum UploadMimeDetectionStrategy
{
    /// <summary>
    /// Every detector must detect a non-null MIME type and all detectors must agree on the same MIME type
    /// (case-insensitive). Returns an empty result if any detector returns <see langword="null"/> or disagrees.
    /// </summary>
    Unanimous = 0,

    /// <summary>
    /// At least one detector must detect a non-null MIME type, and every detector that returns a non-null MIME type
    /// must agree (case-insensitive). Detectors returning <see langword="null"/> abstain.
    /// </summary>
    Consensus = 1,

    /// <summary>Returns the first non-null detection result in detector registration order.</summary>
    FirstDetected = 2,
}

/// <summary>Options for <see cref="CompositeUploadMimeDetector"/>.</summary>
public sealed class CompositeUploadMimeDetectorOptions
{
    public const int DefaultNonSeekableInspectionBytes = 64 * 1024;
    public const int MaximumNonSeekableInspectionBytes = 1024 * 1024;

    /// <summary>Controls whether detectors run sequentially or in parallel. Defaults to <see cref="UploadExecutionMode.Sequential"/>.</summary>
    public UploadExecutionMode ExecutionMode { get; init; } = UploadExecutionMode.Sequential;

    /// <summary>Controls how multiple detection results are combined. Defaults to <see cref="UploadMimeDetectionStrategy.Unanimous"/>.</summary>
    public UploadMimeDetectionStrategy Strategy { get; init; } = UploadMimeDetectionStrategy.Unanimous;

    /// <summary>Maximum prefix bytes buffered when a non-seekable stream is passed to multiple detectors.</summary>
    public int NonSeekableInspectionBytes { get; init; } = DefaultNonSeekableInspectionBytes;
}

/// <summary>
/// Combines multiple <see cref="IUploadMimeDetector"/> instances sequentially or in parallel
/// and returns the aggregated MIME type, canonical extension, extension-match status, and per-detector outcomes.
/// </summary>
public sealed class CompositeUploadMimeDetector : IProgressReportingUploadMimeDetector
{
    private readonly IUploadMimeDetector[] _detectors;
    private readonly UploadExecutionMode _executionMode;
    private readonly UploadMimeDetectionStrategy _strategy;
    private readonly int _nonSeekableInspectionBytes;

    public CompositeUploadMimeDetector(
        IEnumerable<IUploadMimeDetector> detectors,
        CompositeUploadMimeDetectorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(detectors);
        var list = detectors as IUploadMimeDetector[] ?? [.. detectors];
        if (list.Length == 0)
        {
            throw new ArgumentException("Configure at least one MIME detector.", nameof(detectors));
        }

        if (Array.Exists(list, static detector => detector is null))
        {
            throw new ArgumentException("Configured MIME detectors cannot contain null entries.", nameof(detectors));
        }

        var effectiveOptions = options ?? new CompositeUploadMimeDetectorOptions();
        if (!Enum.IsDefined(effectiveOptions.ExecutionMode))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Unsupported execution mode.");
        }

        if (!Enum.IsDefined(effectiveOptions.Strategy))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Unsupported MIME detection strategy.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(effectiveOptions.NonSeekableInspectionBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            effectiveOptions.NonSeekableInspectionBytes,
            CompositeUploadMimeDetectorOptions.MaximumNonSeekableInspectionBytes);

        _detectors = list;
        _executionMode = effectiveOptions.ExecutionMode;
        _strategy = effectiveOptions.Strategy;
        _nonSeekableInspectionBytes = effectiveOptions.NonSeekableInspectionBytes;
    }

    public IReadOnlyList<IUploadMimeDetector> Detectors => _detectors;

    public UploadExecutionMode ExecutionMode => _executionMode;

    public UploadMimeDetectionStrategy Strategy => _strategy;

    /// <inheritdoc />
    public async ValueTask<string?> DetectAsync(
        Stream source,
        CancellationToken cancellationToken)
    {
        var result = await DetectResultAsync(source, fileName: null, cancellationToken).ConfigureAwait(false);
        return result.MimeType;
    }

    /// <inheritdoc />
    public ValueTask<UploadMimeDetectionResult> DetectResultAsync(
        Stream source,
        string? fileName = null,
        CancellationToken cancellationToken = default) =>
        DetectResultAsync(source, fileName, progressCallback: null, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<UploadMimeDetectionResult> DetectResultAsync(
        Stream source,
        string? fileName,
        Func<UploadMimeDetectorProgressUpdate, CancellationToken, ValueTask>? progressCallback,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();

        if (_detectors.Length == 1)
        {
            var single = await RunSingleDetectorAsync(
                _detectors[0],
                source,
                fileName,
                progressCallback,
                cancellationToken).ConfigureAwait(false);
            return single.Result with { Detectors = single.Outcomes };
        }

        if (!source.CanSeek)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(_nonSeekableInspectionBytes);
            try
            {
                var read = await source.ReadAtLeastAsync(
                    buffer.AsMemory(0, _nonSeekableInspectionBytes),
                    _nonSeekableInspectionBytes,
                    throwOnEndOfStream: false,
                    cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                using var memory = new MemoryStream(buffer, 0, read, writable: false, publiclyVisible: true);
                return await DetectSeekableAsync(memory, fileName, progressCallback, cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }

        return await DetectSeekableAsync(source, fileName, progressCallback, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<UploadMimeDetectionResult> DetectSeekableAsync(
        Stream source,
        string? fileName,
        Func<UploadMimeDetectorProgressUpdate, CancellationToken, ValueTask>? progressCallback,
        CancellationToken cancellationToken)
    {
        if (_executionMode == UploadExecutionMode.Parallel)
        {
            return await DetectParallelAsync(source, fileName, progressCallback, cancellationToken)
                .ConfigureAwait(false);
        }

        return await DetectSequentialAsync(source, fileName, progressCallback, cancellationToken)
            .ConfigureAwait(false);
    }

    private async ValueTask<UploadMimeDetectionResult> DetectSequentialAsync(
        Stream source,
        string? fileName,
        Func<UploadMimeDetectorProgressUpdate, CancellationToken, ValueTask>? progressCallback,
        CancellationToken cancellationToken)
    {
        var origin = source.Position;
        var results = new List<UploadMimeDetectionResult>(_detectors.Length);
        var outcomes = new List<UploadMimeDetectorOutcome>(_detectors.Length);
        string? agreedMime = null;

        try
        {
            for (var i = 0; i < _detectors.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                source.Position = origin;
                var run = await RunSingleDetectorAsync(
                    _detectors[i],
                    source,
                    fileName,
                    progressCallback,
                    cancellationToken).ConfigureAwait(false);
                results.Add(run.Result);
                outcomes.AddRange(run.Outcomes);

                if (TryShortCircuitSequential(run.Result, fileName, ref agreedMime, out var shortCircuit))
                {
                    await EmitSkippedDetectorsAsync(i + 1, outcomes, progressCallback, cancellationToken)
                        .ConfigureAwait(false);
                    return shortCircuit with { Detectors = outcomes };
                }
            }
        }
        finally
        {
            source.Position = origin;
        }

        return CombineResults(results, fileName) with { Detectors = outcomes };
    }

    private async ValueTask EmitSkippedDetectorsAsync(
        int startIndex,
        List<UploadMimeDetectorOutcome> outcomes,
        Func<UploadMimeDetectorProgressUpdate, CancellationToken, ValueTask>? progressCallback,
        CancellationToken cancellationToken)
    {
        for (var j = startIndex; j < _detectors.Length; j++)
        {
            var skippedName = UploadComponentProgressHelper.ResolveDetectorName(_detectors[j]);
            outcomes.Add(new UploadMimeDetectorOutcome(skippedName, UploadMimeDetectorStatus.Skipped));
            await UploadComponentProgressHelper.InvokeCallbackSafelyAsync(
                progressCallback,
                new UploadMimeDetectorProgressUpdate(skippedName, UploadMimeDetectorStatus.Skipped),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private bool TryShortCircuitSequential(
        UploadMimeDetectionResult current,
        string? fileName,
        ref string? agreedMime,
        out UploadMimeDetectionResult shortCircuit)
    {
        var detectedMime = NormalizeMime(current.MimeType);
        if (_strategy == UploadMimeDetectionStrategy.FirstDetected)
        {
            if (detectedMime is not null)
            {
                shortCircuit = NormalizeResult(current, detectedMime, fileName);
                return true;
            }

            shortCircuit = default!;
            return false;
        }

        if (detectedMime is null)
        {
            shortCircuit = EmptyResult(fileName);
            return _strategy == UploadMimeDetectionStrategy.Unanimous;
        }

        if (!TryAgreeMime(detectedMime, ref agreedMime))
        {
            shortCircuit = EmptyResult(fileName);
            return true;
        }

        shortCircuit = default!;
        return false;
    }

    private async ValueTask<UploadMimeDetectionResult> DetectParallelAsync(
        Stream source,
        string? fileName,
        Func<UploadMimeDetectorProgressUpdate, CancellationToken, ValueTask>? progressCallback,
        CancellationToken cancellationToken)
    {
        using var views = ConcurrentStreamViews.Create(source, _detectors.Length);
        using var callbackGate = progressCallback is null ? null : new SemaphoreSlim(1, 1);
        var serializedCallback = UploadComponentProgressHelper.SerializeCallback(progressCallback, callbackGate);
        var tasks = new Task<SingleDetectorRun>[_detectors.Length];
        for (var i = 0; i < _detectors.Length; i++)
        {
            var detector = _detectors[i];
            var view = views.Views[i];
            tasks[i] = Task.Run(
                () => RunSingleDetectorAsync(detector, view, fileName, serializedCallback, cancellationToken).AsTask(),
                CancellationToken.None);
        }

        var runs = await Task.WhenAll(tasks).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var results = new UploadMimeDetectionResult[runs.Length];
        var outcomes = new List<UploadMimeDetectorOutcome>(runs.Length);
        for (var i = 0; i < runs.Length; i++)
        {
            results[i] = runs[i].Result;
            outcomes.AddRange(runs[i].Outcomes);
        }

        return CombineResults(results, fileName) with { Detectors = outcomes };
    }

    private static async ValueTask<SingleDetectorRun> RunSingleDetectorAsync(
        IUploadMimeDetector detector,
        Stream source,
        string? fileName,
        Func<UploadMimeDetectorProgressUpdate, CancellationToken, ValueTask>? progressCallback,
        CancellationToken cancellationToken)
    {
        if (detector is IProgressReportingUploadMimeDetector reportingDetector)
        {
            var nestedResult = await reportingDetector
                .DetectResultAsync(source, fileName, progressCallback, cancellationToken)
                .ConfigureAwait(false);
            var nestedOutcomes = nestedResult.Detectors
                                 ?? [CreateCompletedOutcome(UploadComponentProgressHelper.ResolveDetectorName(detector), nestedResult)];
            return new SingleDetectorRun(nestedResult, nestedOutcomes);
        }

        var detectorName = UploadComponentProgressHelper.ResolveDetectorName(detector);
        await UploadComponentProgressHelper.InvokeCallbackSafelyAsync(
            progressCallback,
            new UploadMimeDetectorProgressUpdate(detectorName, UploadMimeDetectorStatus.InProgress),
            cancellationToken).ConfigureAwait(false);

        try
        {
            var current = await detector.DetectResultAsync(source, fileName, cancellationToken).ConfigureAwait(false);
            var outcome = CreateCompletedOutcome(detectorName, current);
            await UploadComponentProgressHelper.InvokeCallbackSafelyAsync(
                progressCallback,
                new UploadMimeDetectorProgressUpdate(
                    detectorName,
                    UploadMimeDetectorStatus.Completed,
                    outcome.MimeType,
                    outcome.Extension,
                    outcome.ExtensionMatchesMimeType),
                cancellationToken).ConfigureAwait(false);
            return new SingleDetectorRun(current, [outcome]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await UploadComponentProgressHelper.InvokeCallbackSafelyAsync(
                progressCallback,
                new UploadMimeDetectorProgressUpdate(
                    detectorName,
                    UploadMimeDetectorStatus.Failed,
                    Error: ex.Message),
                CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private static UploadMimeDetectorOutcome CreateCompletedOutcome(
        string detectorName,
        UploadMimeDetectionResult result) =>
        new(
            detectorName,
            UploadMimeDetectorStatus.Completed,
            NormalizeMime(result.MimeType),
            result.Extension,
            result.ExtensionMatchesMimeType);

    private readonly record struct SingleDetectorRun(
        UploadMimeDetectionResult Result,
        IReadOnlyList<UploadMimeDetectorOutcome> Outcomes);

    private UploadMimeDetectionResult CombineResults(
        IReadOnlyList<UploadMimeDetectionResult> results,
        string? fileName)
    {
        if (_strategy == UploadMimeDetectionStrategy.FirstDetected)
        {
            return FindFirstDetectedResult(results, fileName);
        }

        string? agreedMime = null;
        string? preferredExtension = null;
        List<string>? knownExtensions = null;
        var anyDetectorMatchedExtension = false;

        for (var i = 0; i < results.Count; i++)
        {
            var current = results[i];
            var mime = NormalizeMime(current.MimeType);
            if (mime is null)
            {
                if (_strategy == UploadMimeDetectionStrategy.Unanimous)
                {
                    return EmptyResult(fileName);
                }

                continue;
            }

            if (!TryAgreeMime(mime, ref agreedMime))
            {
                return EmptyResult(fileName);
            }

            CollectExtensionHints(
                current,
                ref preferredExtension,
                ref knownExtensions,
                ref anyDetectorMatchedExtension);
        }

        if (agreedMime is null)
        {
            return EmptyResult(fileName);
        }

        var combined = UploadMimeExtensionMap.CreateResult(agreedMime, fileName, preferredExtension, knownExtensions);
        return ApplyExtensionMatchOverride(combined, fileName, anyDetectorMatchedExtension);
    }

    private static UploadMimeDetectionResult FindFirstDetectedResult(
        IReadOnlyList<UploadMimeDetectionResult> results,
        string? fileName)
    {
        for (var i = 0; i < results.Count; i++)
        {
            var candidate = results[i];
            if (NormalizeMime(candidate.MimeType) is { } mime)
            {
                return NormalizeResult(candidate, mime, fileName);
            }
        }

        return EmptyResult(fileName);
    }

    private static void CollectExtensionHints(
        UploadMimeDetectionResult current,
        ref string? preferredExtension,
        ref List<string>? knownExtensions,
        ref bool anyDetectorMatchedExtension)
    {
        var normalizedExt = UploadMimeExtensionMap.NormalizeExtension(current.Extension);
        if (normalizedExt is not null)
        {
            preferredExtension ??= normalizedExt;
            (knownExtensions ??= []).Add(normalizedExt);
        }

        if (current.ExtensionMatchesMimeType == true)
        {
            anyDetectorMatchedExtension = true;
        }
    }

    private static bool TryAgreeMime(
        string candidateMime,
        ref string? agreedMime)
    {
        if (agreedMime is null)
        {
            agreedMime = candidateMime;
            return true;
        }

        return string.Equals(agreedMime, candidateMime, StringComparison.OrdinalIgnoreCase);
    }

    private static string? NormalizeMime(string? mimeType) =>
        string.IsNullOrWhiteSpace(mimeType) ? null : mimeType.Trim();

    private static UploadMimeDetectionResult ApplyExtensionMatchOverride(
        UploadMimeDetectionResult result,
        string? fileName,
        bool matchedByDetector) =>
        matchedByDetector && !string.IsNullOrWhiteSpace(fileName) && result.ExtensionMatchesMimeType != true
            ? result with { ExtensionMatchesMimeType = true }
            : result;

    private static UploadMimeDetectionResult NormalizeResult(
        UploadMimeDetectionResult result,
        string mimeType,
        string? fileName)
    {
        var normalized = UploadMimeExtensionMap.CreateResult(mimeType, fileName, result.Extension);
        if (result.ExtensionMatchesMimeType == true && !string.IsNullOrWhiteSpace(fileName) &&
            normalized.ExtensionMatchesMimeType != true)
        {
            return normalized with { ExtensionMatchesMimeType = true };
        }

        return normalized;
    }

    private static UploadMimeDetectionResult EmptyResult(string? fileName) =>
        new(null, null, string.IsNullOrWhiteSpace(fileName) ? null : false);
}
