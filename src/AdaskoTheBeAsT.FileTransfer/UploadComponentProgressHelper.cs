using System.Diagnostics;

namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>
/// Shared helper for resolving stable MIME detector and malware scanner names and translating
/// inspection/scan outcomes into per-component progress telemetry.
/// </summary>
public static class UploadComponentProgressHelper
{
    public static string ResolveDetectorName(IUploadMimeDetector detector)
    {
        ArgumentNullException.ThrowIfNull(detector);
        if (detector is INamedUploadMimeDetector named && !string.IsNullOrWhiteSpace(named.DetectorName))
        {
            return named.DetectorName.Trim();
        }

        return detector.GetType().Name;
    }

    public static string ResolveScannerName(IUploadScanner scanner)
    {
        ArgumentNullException.ThrowIfNull(scanner);
        if (scanner is INamedUploadScanner named && !string.IsNullOrWhiteSpace(named.ScannerName))
        {
            return named.ScannerName.Trim();
        }

        return scanner.GetType().Name;
    }

    public static UploadScannerStatus MapTerminalStatus(ScanVerdict verdict) =>
        verdict == ScanVerdict.Unavailable
            ? UploadScannerStatus.Failed
            : UploadScannerStatus.Completed;

    public static UploadScannerProgressUpdate FromEngineOutcome(UploadScanEngineOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        var findings = outcome.EffectiveFindings;
        string? detail = null;
        if (findings.Count > 0)
        {
            var labels = new string[findings.Count];
            for (var i = 0; i < findings.Count; i++)
            {
                var finding = findings[i];
                labels[i] = string.IsNullOrWhiteSpace(finding.EngineName)
                    ? finding.Identifier
                    : $"{finding.EngineName}:{finding.Identifier}";
            }

            detail = string.Join(", ", labels);
        }

        return new UploadScannerProgressUpdate(
            outcome.EngineName,
            MapTerminalStatus(outcome.Verdict),
            outcome.Verdict,
            Detail: detail,
            Error: outcome.ErrorMessage,
            DurationMilliseconds: outcome.Duration > TimeSpan.Zero ? outcome.Duration.TotalMilliseconds : null,
            RulesOrDatabaseVersion: outcome.RulesOrDatabaseVersion);
    }

    public static async ValueTask ReportScanResultUpdatesAsync(
        string startedScannerName,
        UploadScanResult result,
        Func<UploadScannerProgressUpdate, CancellationToken, ValueTask>? progressCallback,
        CancellationToken cancellationToken)
    {
        if (progressCallback is null)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(result);
        var engines = result.EffectiveEngines;
        if (engines.Count > 0)
        {
            var matchedStarted = false;
            for (var i = 0; i < engines.Count; i++)
            {
                var engine = engines[i];
                if (string.Equals(engine.EngineName, startedScannerName, StringComparison.OrdinalIgnoreCase))
                {
                    matchedStarted = true;
                }

                await InvokeCallbackSafelyAsync(
                    progressCallback,
                    FromEngineOutcome(engine),
                    cancellationToken).ConfigureAwait(false);
            }

            if (matchedStarted)
            {
                return;
            }
        }

        await InvokeCallbackSafelyAsync(
            progressCallback,
            new UploadScannerProgressUpdate(
                startedScannerName,
                MapTerminalStatus(result.Verdict),
                result.Verdict,
                Detail: result.FormatSummary(),
                Error: result.ErrorMessage,
                DurationMilliseconds: result.Duration > TimeSpan.Zero ? result.Duration.TotalMilliseconds : null,
                RulesOrDatabaseVersion: result.RulesOrDatabaseVersion),
            cancellationToken).ConfigureAwait(false);
    }

    public static async ValueTask InvokeCallbackSafelyAsync<TUpdate>(
        Func<TUpdate, CancellationToken, ValueTask>? progressCallback,
        TUpdate update,
        CancellationToken cancellationToken)
    {
        if (progressCallback is null)
        {
            return;
        }

        try
        {
            await progressCallback(update, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            /* Telemetry must not change the upload outcome. */
        }
    }

    public static Func<TUpdate, CancellationToken, ValueTask>? SerializeCallback<TUpdate>(
        Func<TUpdate, CancellationToken, ValueTask>? callback,
        SemaphoreSlim? gate)
    {
        if (callback is null || gate is null)
        {
            return callback;
        }

        return async (update, token) =>
        {
            await gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await callback(update, token).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        };
    }

    public static async Task<(ScanVerdict Verdict, UploadScanResult? Details, string ScanMode)>
        ScanStagedOrStreamWithProgressAsync(
            IUploadScanner scanner,
            StagedScanFile? stagedFile,
            Stream source,
            long length,
            int fileNumber,
            IUploadProgress? progress,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scanner);
        ArgumentNullException.ThrowIfNull(source);

        var scannerProgress = progress is IUploadScannerProgress ? progress : null;
        var useStaged = stagedFile is not null && scanner is IStagedUploadScanner;
        var scanMode = useStaged ? "staged" : "stream";

        if (scanner is IProgressReportingUploadScanner reportingScanner)
        {
            return await ScanWithReportingScannerAsync(
                reportingScanner,
                stagedFile,
                source,
                length,
                fileNumber,
                scannerProgress,
                useStaged,
                scanMode,
                cancellationToken).ConfigureAwait(false);
        }

        return await ScanWithNonReportingScannerAsync(
            scanner,
            stagedFile,
            source,
            length,
            fileNumber,
            scannerProgress,
            useStaged,
            scanMode,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<(ScanVerdict Verdict, UploadScanResult? Details, string ScanMode)>
        ScanWithReportingScannerAsync(
            IProgressReportingUploadScanner reportingScanner,
            StagedScanFile? stagedFile,
            Stream source,
            long length,
            int fileNumber,
            IUploadProgress? scannerProgress,
            bool useStaged,
            string scanMode,
            CancellationToken cancellationToken)
    {
        using var gate = scannerProgress is null ? null : new SemaphoreSlim(1, 1);
        var callback = CreateSerializedScannerCallback(scannerProgress, fileNumber, gate);
        var details = useStaged
            ? await reportingScanner
                .ScanStagedFileDetailedAsync(stagedFile!, callback, cancellationToken)
                .ConfigureAwait(false)
            : await reportingScanner
                .ScanDetailedAsync(source, length, callback, cancellationToken)
                .ConfigureAwait(false);
        return (details?.Verdict ?? ScanVerdict.Unavailable, details, scanMode);
    }

    private static async Task<(ScanVerdict Verdict, UploadScanResult? Details, string ScanMode)>
        ScanWithNonReportingScannerAsync(
            IUploadScanner scanner,
            StagedScanFile? stagedFile,
            Stream source,
            long length,
            int fileNumber,
            IUploadProgress? scannerProgress,
            bool useStaged,
            string scanMode,
            CancellationToken cancellationToken)
    {
        var scannerName = ResolveScannerName(scanner);
        var started = Stopwatch.GetTimestamp();
        if (scannerProgress is not null)
        {
            await UploadPipeline.ReportScannerAsync(
                scannerProgress,
                new UploadScannerProgress(fileNumber, scannerName, UploadScannerStatus.InProgress),
                cancellationToken).ConfigureAwait(false);
        }

        try
        {
            if (scanner is IDetailedUploadScanner detailedScanner)
            {
                return await ScanWithDetailedScannerAsync(
                    detailedScanner,
                    stagedFile,
                    source,
                    length,
                    fileNumber,
                    scannerName,
                    scannerProgress,
                    useStaged,
                    scanMode,
                    started,
                    cancellationToken).ConfigureAwait(false);
            }

            return await ScanWithPlainScannerAsync(
                scanner,
                stagedFile,
                source,
                length,
                fileNumber,
                scannerName,
                scannerProgress,
                useStaged,
                scanMode,
                started,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await ReportScannerFailureAsync(scannerProgress, fileNumber, scannerName, ex, started)
                .ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<(ScanVerdict Verdict, UploadScanResult? Details, string ScanMode)>
        ScanWithDetailedScannerAsync(
            IDetailedUploadScanner detailedScanner,
            StagedScanFile? stagedFile,
            Stream source,
            long length,
            int fileNumber,
            string scannerName,
            IUploadProgress? scannerProgress,
            bool useStaged,
            string scanMode,
            long started,
            CancellationToken cancellationToken)
    {
        var details = useStaged
            ? await detailedScanner.ScanStagedFileDetailedAsync(stagedFile!, cancellationToken)
                .ConfigureAwait(false)
            : await detailedScanner.ScanDetailedAsync(source, length, cancellationToken)
                .ConfigureAwait(false);
        var verdict = details?.Verdict ?? ScanVerdict.Unavailable;
        await ReportNonReportingDetailedResultAsync(
            scannerProgress,
            fileNumber,
            scannerName,
            details,
            started,
            cancellationToken).ConfigureAwait(false);
        return (verdict, details, scanMode);
    }

    private static async Task<(ScanVerdict Verdict, UploadScanResult? Details, string ScanMode)>
        ScanWithPlainScannerAsync(
            IUploadScanner scanner,
            StagedScanFile? stagedFile,
            Stream source,
            long length,
            int fileNumber,
            string scannerName,
            IUploadProgress? scannerProgress,
            bool useStaged,
            string scanMode,
            long started,
            CancellationToken cancellationToken)
    {
        var plainVerdict = useStaged
            ? await ((IStagedUploadScanner)scanner).ScanStagedFileAsync(stagedFile!, cancellationToken)
                .ConfigureAwait(false)
            : await scanner.ScanAsync(source, length, cancellationToken).ConfigureAwait(false);
        if (scannerProgress is not null)
        {
            await UploadPipeline.ReportScannerAsync(
                scannerProgress,
                new UploadScannerProgress(
                    fileNumber,
                    scannerName,
                    MapTerminalStatus(plainVerdict),
                    plainVerdict,
                    DurationMilliseconds: Stopwatch.GetElapsedTime(started).TotalMilliseconds),
                cancellationToken).ConfigureAwait(false);
        }

        return (plainVerdict, null, scanMode);
    }

    private static ValueTask ReportScannerFailureAsync(
        IUploadProgress? scannerProgress,
        int fileNumber,
        string scannerName,
        Exception ex,
        long started) =>
        scannerProgress is null
            ? ValueTask.CompletedTask
            : UploadPipeline.ReportScannerAsync(
                scannerProgress,
                new UploadScannerProgress(
                    fileNumber,
                    scannerName,
                    UploadScannerStatus.Failed,
                    ScanVerdict.Unavailable,
                    Error: ex.Message,
                    DurationMilliseconds: Stopwatch.GetElapsedTime(started).TotalMilliseconds),
                CancellationToken.None);

    public static async Task<(ScanVerdict Verdict, UploadScanResult? Details)> ScanStreamWithProgressAsync(
        IUploadScanner scanner,
        Stream source,
        long length,
        int fileNumber,
        IUploadProgress? progress,
        CancellationToken cancellationToken)
    {
        var (verdict, details, _) = await ScanStagedOrStreamWithProgressAsync(
            scanner,
            stagedFile: null,
            source,
            length,
            fileNumber,
            progress,
            cancellationToken).ConfigureAwait(false);
        return (verdict, details);
    }

    internal static Func<UploadScannerProgressUpdate, CancellationToken, ValueTask>? CreateSerializedScannerCallback(
        IUploadProgress? progress,
        int fileNumber,
        SemaphoreSlim? gate)
    {
        if (progress is not IUploadScannerProgress || gate is null)
        {
            return null;
        }

        return async (update, token) =>
        {
            await gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await UploadPipeline.ReportScannerAsync(
                    progress,
                    new UploadScannerProgress(
                        fileNumber,
                        update.ScannerName,
                        update.Status,
                        update.Verdict,
                        update.Detail,
                        update.Error,
                        update.DurationMilliseconds,
                        update.RulesOrDatabaseVersion),
                    token).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        };
    }

    internal static Func<UploadMimeDetectorProgressUpdate, CancellationToken, ValueTask>? CreateSerializedDetectorCallback(
        IUploadProgress? progress,
        int fileNumber,
        SemaphoreSlim? gate)
    {
        if (progress is not IUploadMimeDetectorProgress || gate is null)
        {
            return null;
        }

        return async (update, token) =>
        {
            await gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await UploadPipeline.ReportMimeDetectorAsync(
                    progress,
                    new UploadMimeDetectorProgress(
                        fileNumber,
                        update.DetectorName,
                        update.Status,
                        update.MimeType,
                        update.Extension,
                        update.ExtensionMatchesMimeType,
                        update.Error),
                    token).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        };
    }

    private static async ValueTask ReportNonReportingDetailedResultAsync(
        IUploadProgress? scannerProgress,
        int fileNumber,
        string scannerName,
        UploadScanResult? details,
        long startedTimestamp,
        CancellationToken cancellationToken)
    {
        if (scannerProgress is null)
        {
            return;
        }

        if (details is not null)
        {
            await ReportScanResultUpdatesAsync(
                scannerName,
                details,
                CreateDirectScannerCallback(scannerProgress, fileNumber),
                cancellationToken).ConfigureAwait(false);
            return;
        }

        await UploadPipeline.ReportScannerAsync(
            scannerProgress,
            new UploadScannerProgress(
                fileNumber,
                scannerName,
                UploadScannerStatus.Failed,
                ScanVerdict.Unavailable,
                DurationMilliseconds: Stopwatch.GetElapsedTime(startedTimestamp).TotalMilliseconds),
            cancellationToken).ConfigureAwait(false);
    }

    private static Func<UploadScannerProgressUpdate, CancellationToken, ValueTask> CreateDirectScannerCallback(
        IUploadProgress progress,
        int fileNumber) =>
        (update, token) => UploadPipeline.ReportScannerAsync(
            progress,
            new UploadScannerProgress(
                fileNumber,
                update.ScannerName,
                update.Status,
                update.Verdict,
                update.Detail,
                update.Error,
                update.DurationMilliseconds,
                update.RulesOrDatabaseVersion),
            token);
}
