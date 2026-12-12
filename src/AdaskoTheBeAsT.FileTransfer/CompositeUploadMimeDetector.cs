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
/// and returns the aggregated MIME type, canonical extension, and extension-match status.
/// </summary>
public sealed class CompositeUploadMimeDetector : IUploadMimeDetector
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
    public async ValueTask<UploadMimeDetectionResult> DetectResultAsync(
        Stream source,
        string? fileName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();

        if (_detectors.Length == 1)
        {
            return await _detectors[0].DetectResultAsync(source, fileName, cancellationToken).ConfigureAwait(false);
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
                return await DetectSeekableAsync(memory, fileName, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }

        return await DetectSeekableAsync(source, fileName, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<UploadMimeDetectionResult> DetectSeekableAsync(
        Stream source,
        string? fileName,
        CancellationToken cancellationToken)
    {
        if (_executionMode == UploadExecutionMode.Parallel)
        {
            return await DetectParallelAsync(source, fileName, cancellationToken).ConfigureAwait(false);
        }

        return await DetectSequentialAsync(source, fileName, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<UploadMimeDetectionResult> DetectSequentialAsync(
        Stream source,
        string? fileName,
        CancellationToken cancellationToken)
    {
        var origin = source.Position;
        var results = new List<UploadMimeDetectionResult>(_detectors.Length);
        string? agreedMime = null;

        try
        {
            for (var i = 0; i < _detectors.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                source.Position = origin;
                var current = await _detectors[i].DetectResultAsync(source, fileName, cancellationToken)
                    .ConfigureAwait(false);
                results.Add(current);

                var detectedMime = string.IsNullOrWhiteSpace(current.MimeType) ? null : current.MimeType.Trim();
                switch (_strategy)
                {
                    case UploadMimeDetectionStrategy.FirstDetected:
                        if (detectedMime is not null)
                        {
                            return NormalizeResult(current, detectedMime, fileName);
                        }

                        break;
                    case UploadMimeDetectionStrategy.Unanimous:
                        if (detectedMime is null)
                        {
                            return EmptyResult(fileName);
                        }

                        if (agreedMime is null)
                        {
                            agreedMime = detectedMime;
                        }
                        else if (!string.Equals(agreedMime, detectedMime, StringComparison.OrdinalIgnoreCase))
                        {
                            return EmptyResult(fileName);
                        }

                        break;
                    case UploadMimeDetectionStrategy.Consensus:
                        if (detectedMime is not null)
                        {
                            if (agreedMime is null)
                            {
                                agreedMime = detectedMime;
                            }
                            else if (!string.Equals(agreedMime, detectedMime, StringComparison.OrdinalIgnoreCase))
                            {
                                return EmptyResult(fileName);
                            }
                        }

                        break;
                }
            }
        }
        finally
        {
            source.Position = origin;
        }

        return CombineResults(results, fileName);
    }

    private async ValueTask<UploadMimeDetectionResult> DetectParallelAsync(
        Stream source,
        string? fileName,
        CancellationToken cancellationToken)
    {
        using var views = ConcurrentStreamViews.Create(source, _detectors.Length);
        var tasks = new Task<UploadMimeDetectionResult>[_detectors.Length];
        for (var i = 0; i < _detectors.Length; i++)
        {
            var detector = _detectors[i];
            var view = views.Views[i];
            tasks[i] = Task.Run(
                () => detector.DetectResultAsync(view, fileName, cancellationToken).AsTask(),
                CancellationToken.None);
        }

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return CombineResults(results, fileName);
    }

    private UploadMimeDetectionResult CombineResults(
        IReadOnlyList<UploadMimeDetectionResult> results,
        string? fileName)
    {
        if (_strategy == UploadMimeDetectionStrategy.FirstDetected)
        {
            for (var i = 0; i < results.Count; i++)
            {
                var candidate = results[i];
                if (!string.IsNullOrWhiteSpace(candidate.MimeType))
                {
                    return NormalizeResult(candidate, candidate.MimeType.Trim(), fileName);
                }
            }

            return EmptyResult(fileName);
        }

        string? agreedMime = null;
        string? preferredExtension = null;
        List<string>? knownExtensions = null;
        var anyDetectorMatchedExtension = false;

        for (var i = 0; i < results.Count; i++)
        {
            var current = results[i];
            var mime = string.IsNullOrWhiteSpace(current.MimeType) ? null : current.MimeType.Trim();
            if (mime is null)
            {
                if (_strategy == UploadMimeDetectionStrategy.Unanimous)
                {
                    return EmptyResult(fileName);
                }

                continue;
            }

            if (agreedMime is null)
            {
                agreedMime = mime;
            }
            else if (!string.Equals(agreedMime, mime, StringComparison.OrdinalIgnoreCase))
            {
                return EmptyResult(fileName);
            }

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

        if (agreedMime is null)
        {
            return EmptyResult(fileName);
        }

        var combined = UploadMimeExtensionMap.CreateResult(agreedMime, fileName, preferredExtension, knownExtensions);
        if (anyDetectorMatchedExtension && !string.IsNullOrWhiteSpace(fileName) &&
            combined.ExtensionMatchesMimeType != true)
        {
            return combined with { ExtensionMatchesMimeType = true };
        }

        return combined;
    }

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
