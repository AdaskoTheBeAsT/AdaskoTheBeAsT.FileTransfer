using System.Diagnostics;
using AdaskoTheBeAsT.FileScan.Abstractions;
using AdaskoTheBeAsT.FileScan.Contracts;
using TransferScanVerdict = AdaskoTheBeAsT.FileTransfer.ScanVerdict;

namespace AdaskoTheBeAsT.FileTransfer.Scanner.FileScan;

/// <summary>
/// Adapts an in-process Layer 2 <see cref="IScanEngine"/> (such as <c>ClamAvScanEngine</c>,
/// <c>YaraXScanEngine</c>, <c>YaraXRemoteScanEngine</c>, or <c>CompositeScanEngine</c>) to
/// <see cref="IUploadScanner"/>, <see cref="IStagedUploadScanner"/>, and <see cref="IDetailedUploadScanner"/>.
/// </summary>
public sealed class FileScanEngineUploadScanner : IStagedUploadScanner, IDetailedUploadScanner
{
    private const string ScannerName = "FileScan.Engine";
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
    public long MaximumFileBytes { get; }

    /// <inheritdoc />
    public async Task<TransferScanVerdict> ScanAsync(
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
                TransferScanVerdict.Incomplete,
                ScannerName,
                0,
                Duration: Stopwatch.GetElapsedTime(started),
                ErrorMessage: "Payload length is out of allowed scanner bounds.");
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
            return FileScanVerdictMapper.MapEngineDetailedResult(result, length, Stopwatch.GetElapsedTime(started));
        }
        catch (Exception error)
        {
            var verdict = FileScanVerdictMapper.MapEngineException(error, cancellationToken);
            return FileScanVerdictMapper.CreateExceptionDetailedResult(
                ScannerName,
                verdict,
                error,
                Stopwatch.GetElapsedTime(started));
        }
    }

    /// <inheritdoc />
    public async Task<TransferScanVerdict> ScanStagedFileAsync(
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
                TransferScanVerdict.Incomplete,
                ScannerName,
                0,
                Duration: Stopwatch.GetElapsedTime(started),
                ErrorMessage: "Payload length is out of allowed scanner bounds.");
        }

        if (_useLocalFileFastPath)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(_timeout);
            var token = deadline.Token;

            try
            {
                var result = await _engine.ScanLocalFileAsync(
                        file.FullPath,
                        expectedLength: file.Length,
                        options: _scanOptions,
                        cancellationToken: token)
                    .ConfigureAwait(false);
                return FileScanVerdictMapper.MapEngineDetailedResult(
                    result,
                    file.Length,
                    Stopwatch.GetElapsedTime(started));
            }
            catch (Exception error)
            {
                var verdict = FileScanVerdictMapper.MapEngineException(error, cancellationToken);
                return FileScanVerdictMapper.CreateExceptionDetailedResult(
                    ScannerName,
                    verdict,
                    error,
                    Stopwatch.GetElapsedTime(started));
            }
        }

        await using var stream = new FileStream(
            file.FullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await ScanDetailedAsync(stream, file.Length, cancellationToken).ConfigureAwait(false);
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
}
