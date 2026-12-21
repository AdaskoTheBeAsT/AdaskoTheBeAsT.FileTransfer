using System.Diagnostics;
using AdaskoTheBeAsT.FileScan.Abstractions;
using AdaskoTheBeAsT.FileScan.Contracts;
using TransferScanVerdict = AdaskoTheBeAsT.FileTransfer.ScanVerdict;

namespace AdaskoTheBeAsT.FileTransfer.Scanner.FileScan;

/// <summary>
/// Adapts an in-process Layer 2 <see cref="IScanEngine"/> (such as <c>ClamAvScanEngine</c>,
/// <c>YaraXScanEngine</c>, <c>YaraXRemoteScanEngine</c>, or <c>CompositeScanEngine</c>) to
/// <see cref="IUploadScanner"/>, <see cref="IStagedUploadScanner"/>, <see cref="IDetailedUploadScanner"/>,
/// and <see cref="IProgressReportingUploadScanner"/>.
/// </summary>
public sealed class FileScanEngineUploadScanner
    : IStagedUploadScanner, IProgressReportingUploadScanner, INamedUploadScanner
{
    private const string DefaultScannerName = "FileScan.Engine";
    private readonly IScanEngine _engine;
    private readonly TimeSpan _timeout;
    private readonly ScanEngineOptions? _scanOptions;
    private readonly bool _useLocalFileFastPath;

    /// <summary>
    /// Creates a <see cref="FileScanEngineUploadScanner"/> wrapping an externally owned <see cref="IScanEngine"/>.
    /// </summary>
    public FileScanEngineUploadScanner(
        IScanEngine engine,
        FileScanEngineUploadScannerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(engine.MaximumFileBytes);

        var validated = ValidateAndCloneOptions(options);
        var engineCap = Math.Min(engine.MaximumFileBytes, UploadLimits.MaximumFileBytes);

        _engine = engine;
        _timeout = validated.Timeout;
        _scanOptions = FileScanVerdictMapper.CloneScanOptions(validated.ScanOptions);
        _useLocalFileFastPath = validated.UseLocalFileFastPath;
        MaximumFileBytes = validated.MaximumFileBytes.HasValue
            ? Math.Min(engineCap, validated.MaximumFileBytes.Value)
            : engineCap;
    }

    /// <inheritdoc />
    public string ScannerName => ResolveEngineName();

    /// <inheritdoc />
    public long MaximumFileBytes { get; }

    /// <inheritdoc />
    public async Task<TransferScanVerdict> ScanAsync(
        Stream source,
        long length,
        CancellationToken cancellationToken) =>
        (await ScanDetailedAsync(source, length, cancellationToken).ConfigureAwait(false)).Verdict;

    /// <inheritdoc />
    public Task<UploadScanResult> ScanDetailedAsync(
        Stream source,
        long length,
        CancellationToken cancellationToken) =>
        ScanDetailedAsync(source, length, progressCallback: null, cancellationToken);

    /// <inheritdoc />
    public async Task<UploadScanResult> ScanDetailedAsync(
        Stream source,
        long length,
        Func<UploadScannerProgressUpdate, CancellationToken, ValueTask>? progressCallback,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(source);
        var started = Stopwatch.GetTimestamp();
        var startedName = progressCallback is null ? null : ResolveEngineName();

        if (progressCallback is not null)
        {
            await UploadComponentProgressHelper.InvokeCallbackSafelyAsync(
                progressCallback,
                new UploadScannerProgressUpdate(startedName!, UploadScannerStatus.InProgress),
                cancellationToken).ConfigureAwait(false);
        }

        UploadScanResult detailed;
        if (length <= 0 || length > MaximumFileBytes)
        {
            detailed = new UploadScanResult(
                TransferScanVerdict.Incomplete,
                startedName ?? DefaultScannerName,
                0,
                Duration: Stopwatch.GetElapsedTime(started),
                ErrorMessage: "Payload length is out of allowed scanner bounds.");
            await ReportProgressIfRequestedAsync(startedName, detailed, progressCallback, cancellationToken)
                .ConfigureAwait(false);
            return detailed;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_timeout);
        var token = deadline.Token;

        try
        {
            var result = await _engine.ScanStreamAsync(
                    source,
                    expectedLength: length,
                    options: _scanOptions,
                    cancellationToken: token)
                .ConfigureAwait(false);
            detailed = FileScanVerdictMapper.MapEngineDetailedResult(result, length, Stopwatch.GetElapsedTime(started));
        }
        catch (Exception error)
        {
            var verdict = FileScanVerdictMapper.MapEngineException(error, cancellationToken);
            detailed = FileScanVerdictMapper.CreateExceptionDetailedResult(
                startedName ?? DefaultScannerName,
                verdict,
                error,
                Stopwatch.GetElapsedTime(started));
        }

        await ReportProgressIfRequestedAsync(startedName, detailed, progressCallback, cancellationToken)
            .ConfigureAwait(false);
        return detailed;
    }

    /// <inheritdoc />
    public async Task<TransferScanVerdict> ScanStagedFileAsync(
        StagedScanFile file,
        CancellationToken cancellationToken) =>
        (await ScanStagedFileDetailedAsync(file, cancellationToken).ConfigureAwait(false)).Verdict;

    /// <inheritdoc />
    public Task<UploadScanResult> ScanStagedFileDetailedAsync(
        StagedScanFile file,
        CancellationToken cancellationToken) =>
        ScanStagedFileDetailedAsync(file, progressCallback: null, cancellationToken);

    /// <inheritdoc />
    public async Task<UploadScanResult> ScanStagedFileDetailedAsync(
        StagedScanFile file,
        Func<UploadScannerProgressUpdate, CancellationToken, ValueTask>? progressCallback,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(file);
        var started = Stopwatch.GetTimestamp();

        if (file.Length <= 0 || file.Length > MaximumFileBytes)
        {
            var startedName = progressCallback is null ? null : ResolveEngineName();
            if (progressCallback is not null)
            {
                await UploadComponentProgressHelper.InvokeCallbackSafelyAsync(
                    progressCallback,
                    new UploadScannerProgressUpdate(startedName!, UploadScannerStatus.InProgress),
                    cancellationToken).ConfigureAwait(false);
            }

            var boundsResult = new UploadScanResult(
                TransferScanVerdict.Incomplete,
                startedName ?? DefaultScannerName,
                0,
                Duration: Stopwatch.GetElapsedTime(started),
                ErrorMessage: "Payload length is out of allowed scanner bounds.");
            await ReportProgressIfRequestedAsync(startedName, boundsResult, progressCallback, cancellationToken)
                .ConfigureAwait(false);
            return boundsResult;
        }

        if (_useLocalFileFastPath)
        {
            var startedName = progressCallback is null ? null : ResolveEngineName();
            if (progressCallback is not null)
            {
                await UploadComponentProgressHelper.InvokeCallbackSafelyAsync(
                    progressCallback,
                    new UploadScannerProgressUpdate(startedName!, UploadScannerStatus.InProgress),
                    cancellationToken).ConfigureAwait(false);
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(_timeout);
            var token = deadline.Token;

            UploadScanResult detailed;
            try
            {
                var result = await _engine.ScanLocalFileAsync(
                        file.FullPath,
                        expectedLength: file.Length,
                        options: _scanOptions,
                        cancellationToken: token)
                    .ConfigureAwait(false);
                detailed = FileScanVerdictMapper.MapEngineDetailedResult(
                    result,
                    file.Length,
                    Stopwatch.GetElapsedTime(started));
            }
            catch (Exception error)
            {
                var verdict = FileScanVerdictMapper.MapEngineException(error, cancellationToken);
                detailed = FileScanVerdictMapper.CreateExceptionDetailedResult(
                    startedName ?? DefaultScannerName,
                    verdict,
                    error,
                    Stopwatch.GetElapsedTime(started));
            }

            await ReportProgressIfRequestedAsync(startedName, detailed, progressCallback, cancellationToken)
                .ConfigureAwait(false);
            return detailed;
        }

        await using var stream = new FileStream(
            file.FullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await ScanDetailedAsync(stream, file.Length, progressCallback, cancellationToken).ConfigureAwait(false);
    }

    internal static FileScanEngineUploadScannerOptions ValidateAndCloneOptions(
        FileScanEngineUploadScannerOptions? options)
    {
        if (options is null)
        {
            return new FileScanEngineUploadScannerOptions();
        }

        if (options.MaximumFileBytes.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaximumFileBytes.Value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(
                options.MaximumFileBytes.Value,
                UploadLimits.MaximumFileBytes);
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.Timeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.Timeout, TimeSpan.FromHours(1));

        return new FileScanEngineUploadScannerOptions
        {
            MaximumFileBytes = options.MaximumFileBytes,
            Timeout = options.Timeout,
            ScanOptions = FileScanVerdictMapper.CloneScanOptions(options.ScanOptions),
            UseLocalFileFastPath = options.UseLocalFileFastPath,
        };
    }

    private string ResolveEngineName() =>
        string.IsNullOrWhiteSpace(_engine.EngineName) ? DefaultScannerName : _engine.EngineName.Trim();

    private static ValueTask ReportProgressIfRequestedAsync(
        string? startedName,
        UploadScanResult detailed,
        Func<UploadScannerProgressUpdate, CancellationToken, ValueTask>? progressCallback,
        CancellationToken cancellationToken) =>
        progressCallback is null
            ? ValueTask.CompletedTask
            : UploadComponentProgressHelper.ReportScanResultUpdatesAsync(
                startedName ?? DefaultScannerName,
                detailed,
                progressCallback,
                cancellationToken);
}
