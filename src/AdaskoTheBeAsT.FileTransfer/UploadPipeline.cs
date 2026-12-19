using System.Diagnostics;

namespace AdaskoTheBeAsT.FileTransfer;

public sealed class UploadPipeline(
    UploadStaging staging,
    UploadMimePolicy mime,
    IUploadScanner scanner)
{
    /// <summary>Gets the staging coordinator used by this pipeline.</summary>
    public UploadStaging Staging => staging;

    /// <summary>Gets the configured malware scanner used by this pipeline.</summary>
    public IUploadScanner Scanner => scanner;

    /// <summary>Returns the ingress policy after applying the scanner's verified size limit.</summary>
    public UploadLimits EffectiveLimits(UploadLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        var maximum = scanner.MaximumFileBytes;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum);
        return limits with { MaxFileBytes = Math.Min(limits.MaxFileBytes, maximum) };
    }

    public Task<UploadBatchResult> RunAsync(
        Func<UploadWorkspace, CancellationToken, Task<IReadOnlyList<UploadField>>> receive,
        IUploadStorage storage,
        UploadLimits limits,
        IUploadProgress? progress = null,
        CancellationToken cancellationToken = default) =>
        RunCoreAsync(
            receive,
            storage,
            limits,
            skipMalwareScan: false,
            modeTag: "sync",
            progress,
            cancellationToken);

    /// <summary>
    /// Stages incoming files, enforces size limits, computes incremental SHA-256 digests, validates MIME types,
    /// and writes validated files to a preliminary quarantine store without running the synchronous malware scan.
    /// Used by Mode 2A/2B asynchronous upload workflows.
    /// </summary>
    public Task<UploadBatchResult> StageToQuarantineAsync(
        Func<UploadWorkspace, CancellationToken, Task<IReadOnlyList<UploadField>>> receive,
        IUploadStorage quarantineStorage,
        UploadLimits limits,
        IUploadProgress? progress = null,
        CancellationToken cancellationToken = default) =>
        RunCoreAsync(
            receive,
            quarantineStorage,
            limits,
            skipMalwareScan: true,
            modeTag: "async_quarantine",
            progress,
            cancellationToken);

    private async Task<UploadBatchResult> RunCoreAsync(
        Func<UploadWorkspace, CancellationToken, Task<IReadOnlyList<UploadField>>> receive,
        IUploadStorage storage,
        UploadLimits limits,
        bool skipMalwareScan,
        string modeTag,
        IUploadProgress? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(receive);
        ArgumentNullException.ThrowIfNull(storage);
        var token = cancellationToken;
        var policy = EffectiveLimits(limits);
        var startTimestamp = Stopwatch.GetTimestamp();
        using var activity = FileTransferTelemetry.StartUploadActivity("FileTransfer.UploadPipeline.Run", modeTag);
        FileTransferTelemetry.RecordUploadStarted(modeTag);

        UploadWorkspace? workspace = null;
        var stored = new List<StoredUpload>();
        IReadOnlyList<UploadField> resultFields;
        long totalStoredBytes = 0;
        try
        {
            token.ThrowIfCancellationRequested();
            workspace = staging.Begin(policy);
            await ReportAsync(progress, new(UploadStage.Receiving), token).ConfigureAwait(false);
            resultFields = await receive(workspace, token).ConfigureAwait(false);
            if (workspace.Files.Count == 0)
            {
                throw new UploadRejectedException(UploadError.InvalidUpload, "At least one file is required.");
            }

            var validated = await ValidateStagedFilesAsync(workspace, skipMalwareScan, progress, activity, token)
                .ConfigureAwait(false);

            // No backend writes until all files have passed inspection.
            totalStoredBytes = await StoreValidatedFilesAsync(workspace, validated, storage, progress, stored, token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var completedWorkspace = workspace;
            workspace = null;
            await completedWorkspace.CleanAsync().ConfigureAwait(false);
        }
        catch (Exception original)
        {
            var failures = await RollbackAndCleanupAsync(storage, stored, workspace, original).ConfigureAwait(false);
            var stage = ClassifyFailureStage(original, failures, token);
            activity?.SetStatus(ActivityStatusCode.Error, original.Message);
            FileTransferTelemetry.RecordUploadCompleted(
                modeTag,
                stage.ToString().ToLowerInvariant(),
                Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
            await ReportAsync(progress, new(stage), CancellationToken.None).ConfigureAwait(false);
            if (failures is not null)
            {
                throw new AggregateException("Upload failed and cleanup requires attention.", failures);
            }

            throw;
        }

        var completedOutcome = skipMalwareScan ? "accepted_async" : "completed";
        activity?.SetTag("filetransfer.files.count", stored.Count);
        activity?.SetTag("filetransfer.bytes", totalStoredBytes);
        FileTransferTelemetry.RecordUploadCompleted(
            modeTag,
            completedOutcome,
            Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds,
            totalStoredBytes);

        if (!skipMalwareScan)
        {
            await ReportAsync(progress, new(UploadStage.Completed), CancellationToken.None).ConfigureAwait(false);
        }

        return new UploadBatchResult(stored.AsReadOnly(), resultFields);
    }

    private async Task<List<ValidatedUpload>> ValidateStagedFilesAsync(
        UploadWorkspace workspace,
        bool skipMalwareScan,
        IUploadProgress? progress,
        Activity? activity,
        CancellationToken token)
    {
        var validated = new List<ValidatedUpload>(workspace.Files.Count);
        foreach (var staged in workspace.Files)
        {
            var number = validated.Count + 1;
            var item = await ValidateSingleFileAsync(staged, number, skipMalwareScan, progress, activity, token)
                .ConfigureAwait(false);
            validated.Add(item);
        }

        return validated;
    }

    private async Task<ValidatedUpload> ValidateSingleFileAsync(
        UploadWorkspace.StagedFile staged,
        int number,
        bool skipMalwareScan,
        IUploadProgress? progress,
        Activity? activity,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!staged.Writer.Closed || staged.Writer.Length == 0)
        {
            throw new UploadRejectedException(UploadError.InvalidUpload, "The file is empty or incomplete.");
        }

        // MIME, scanner and storage read this same handle to the private staged file.
        var source = staged.LockForRead();
        var length = source.Length;
        if (length != staged.Writer.Length)
        {
            throw new InvalidDataException("Staged length did not match the received file.");
        }

        await ReportAsync(progress, new(UploadStage.CheckingMime, number, TotalBytes: length), token)
            .ConfigureAwait(false);
        await ReportFileAsync(
            progress,
            new(number, UploadStage.CheckingMime, UploadFileStageStatus.InProgress),
            token).ConfigureAwait(false);
        var detection = await mime
            .DetectAndRequireAllowedAsync(source, staged.Original.FileName, number, progress, token)
            .ConfigureAwait(false);
        await ReportFileAsync(
            progress,
            new(number, UploadStage.CheckingMime, UploadFileStageStatus.Completed),
            token).ConfigureAwait(false);
        source.Position = 0;

        UploadScanResult? scanResult = null;
        if (!skipMalwareScan)
        {
            scanResult = await ScanValidatedFileAsync(staged, source, length, number, progress, activity, token)
                .ConfigureAwait(false);
        }

        return new ValidatedUpload(
            staged.Key,
            staged.Original,
            detection.MimeType!,
            length,
            detection.Extension,
            detection.ExtensionMatchesMimeType,
            staged.Writer.Sha256Hex)
        {
            MimeDetectors = detection.Detectors,
            ScanResult = scanResult,
        };
    }

    private async Task<UploadScanResult?> ScanValidatedFileAsync(
        UploadWorkspace.StagedFile staged,
        FileStream source,
        long length,
        int number,
        IUploadProgress? progress,
        Activity? activity,
        CancellationToken token)
    {
        await ReportAsync(progress, new(UploadStage.Scanning, number, TotalBytes: length), token)
            .ConfigureAwait(false);
        await ReportFileAsync(
            progress,
            new(number, UploadStage.Scanning, UploadFileStageStatus.InProgress),
            token).ConfigureAwait(false);
        var (verdict, detailedResult) =
            await ScanStagedOrStreamAsync(staged, source, length, number, progress, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (detailedResult is not null && detailedResult.EffectiveFindings.Count > 0)
        {
            activity?.SetTag("filetransfer.scan.findings.count", detailedResult.EffectiveFindings.Count);
        }

        RequireClean(verdict, detailedResult);
        await ReportFileAsync(
            progress,
            new(number, UploadStage.Scanning, UploadFileStageStatus.Completed),
            token).ConfigureAwait(false);
        return detailedResult;
    }

    private static async Task<long> StoreValidatedFilesAsync(
        UploadWorkspace workspace,
        List<ValidatedUpload> validated,
        IUploadStorage storage,
        IUploadProgress? progress,
        List<StoredUpload> stored,
        CancellationToken token)
    {
        var total = validated.Sum(file => file.Length);
        long written = 0;
        for (var i = 0; i < validated.Count; i++)
        {
            var file = validated[i];
            token.ThrowIfCancellationRequested();
            await ReportAsync(progress, new(UploadStage.Storing, i + 1, written, total), token)
                .ConfigureAwait(false);
            await ReportFileAsync(
                progress,
                new(i + 1, UploadStage.Storing, UploadFileStageStatus.InProgress, 0, file.Length),
                token).ConfigureAwait(false);
            var source = workspace.Files[i].LockForRead();
            source.Position = 0;
            var receipt = progress is null
                ? await storage.StoreAsync(file, source, token).ConfigureAwait(false)
                : await StoreWithProgressAsync(
                    storage,
                    file,
                    source,
                    new StorageProgress(progress, i + 1, written, file.Length, total, token),
                    token).ConfigureAwait(false);
            stored.Add(new StoredUpload(file, receipt));
            written += file.Length;
            await ReportAsync(progress, new(UploadStage.Storing, i + 1, written, total), token)
                .ConfigureAwait(false);
            await ReportFileAsync(
                progress,
                new(i + 1, UploadStage.Storing, UploadFileStageStatus.Completed, file.Length, file.Length),
                token).ConfigureAwait(false);
        }

        return written;
    }

    private static async Task<List<Exception>?> RollbackAndCleanupAsync(
        IUploadStorage storage,
        List<StoredUpload> stored,
        UploadWorkspace? workspace,
        Exception original)
    {
        List<Exception>? failures = null;
        for (var i = stored.Count - 1; i >= 0; i--)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await storage.DeleteAsync(stored[i].Storage, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                (failures ??= [original]).Add(
                    new IOException(
                        $"Could not roll back confirmed upload '{stored[i].Storage.Id}'.",
                        error));
            }
        }

        if (workspace is not null)
        {
            try
            {
                await workspace.CleanAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                (failures ??= [original]).Add(error);
            }
        }

        return failures;
    }

    private static UploadStage ClassifyFailureStage(
        Exception original,
        List<Exception>? failures,
        CancellationToken token)
    {
        if (failures is not null)
        {
            return UploadStage.Failed;
        }

        return original switch
        {
            OperationCanceledException when token.IsCancellationRequested => UploadStage.Canceled,
            UploadRejectedException
            {
                Error: not (UploadError.ScannerUnavailable or UploadError.Busy)
            } => UploadStage.Rejected,
            _ => UploadStage.Failed,
        };
    }

    private async Task<(ScanVerdict Verdict, UploadScanResult? Details)> ScanStagedOrStreamAsync(
        UploadWorkspace.StagedFile staged,
        FileStream source,
        long length,
        int fileNumber,
        IUploadProgress? progress,
        CancellationToken cancellationToken)
    {
        var scanStart = Stopwatch.GetTimestamp();
        var scannerName = scanner.GetType().Name;
        var stagedScanFile = scanner is IStagedUploadScanner
            ? new StagedScanFile(
                staged.Key,
                staged.Path,
                staged.RelativePath,
                length,
                staged.Writer.Sha256Hex)
            : null;
        var (verdict, details, scanMode) = await UploadComponentProgressHelper
            .ScanStagedOrStreamWithProgressAsync(
                scanner,
                stagedScanFile,
                source,
                length,
                fileNumber,
                progress,
                cancellationToken)
            .ConfigureAwait(false);

        FileTransferTelemetry.RecordScan(
            scannerName,
            scanMode,
            verdict,
            Stopwatch.GetElapsedTime(scanStart).TotalMilliseconds);
        return (verdict, details);
    }

    public static async ValueTask ReportAsync(
        IUploadProgress? progress,
        UploadProgress update,
        CancellationToken token)
    {
        if (progress is not null)
        {
            try
            {
                await progress.ReportAsync(update, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                /* Telemetry must not change the upload outcome. */
            }
        }
    }

    public static async ValueTask ReportFileAsync(
        IUploadProgress? progress,
        UploadFileProgress update,
        CancellationToken token)
    {
        if (progress is IUploadFileProgress files)
        {
            try
            {
                await files.ReportFileAsync(update, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                /* Telemetry must not change the upload outcome. */
            }
        }
    }

    public static async ValueTask ReportMimeDetectorAsync(
        IUploadProgress? progress,
        UploadMimeDetectorProgress update,
        CancellationToken token)
    {
        if (progress is IUploadMimeDetectorProgress detectorProgress)
        {
            try
            {
                await detectorProgress.ReportMimeDetectorAsync(update, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                /* Telemetry must not change the upload outcome. */
            }
        }
    }

    public static async ValueTask ReportScannerAsync(
        IUploadProgress? progress,
        UploadScannerProgress update,
        CancellationToken token)
    {
        if (progress is IUploadScannerProgress scannerProgress)
        {
            try
            {
                await scannerProgress.ReportScannerAsync(update, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                /* Telemetry must not change the upload outcome. */
            }
        }
    }

    public static async ValueTask ReportStorageTargetAsync(
        IUploadProgress? progress,
        UploadStorageTargetProgress update,
        CancellationToken token)
    {
        if (progress is IUploadStorageProgress storageProgress)
        {
            try
            {
                await storageProgress.ReportStorageTargetAsync(update, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                /* Telemetry must not change the upload outcome. */
            }
        }
    }

    private static async Task<StorageReceipt> StoreWithProgressAsync(
        IUploadStorage storage,
        ValidatedUpload file,
        Stream source,
        StorageProgress progress,
        CancellationToken token)
    {
        try
        {
            return await storage.StoreAsync(file, source, progress, token).ConfigureAwait(false);
        }
        finally { await progress.StopAsync().ConfigureAwait(false); }
    }

    private sealed class StorageProgress(
        IUploadProgress reporter,
        int number,
        long confirmed,
        long length,
        long total,
        CancellationToken token)
        : IStorageTargetProgress
    {
        private readonly Lock _gate = new();

        private readonly Dictionary<string, (long LastBytes, long LastTimestamp)> _targetState =
            new(StringComparer.Ordinal);

        private Task _pending = Task.CompletedTask;
        private Task _pendingTarget = Task.CompletedTask;
        private long _lastReport;
        private long _lastBytes;
        private bool _stopped;

        public void Report(long bytes)
        {
            lock (_gate)
            {
                // Wait for the receipt before reporting a file's full byte count. SDK callbacks may repeat after retries.
                if (_stopped || token.IsCancellationRequested || bytes <= _lastBytes || bytes >= length
                    || !_pending.IsCompleted || (_lastReport != 0 &&
                                                 Stopwatch.GetElapsedTime(_lastReport) <
                                                 TimeSpan.FromMilliseconds(250)))
                {
                    return;
                }

                _lastBytes = bytes;
                _lastReport = Stopwatch.GetTimestamp();
                _pending = ReportTransferAsync(bytes);
            }
        }

        public void ReportTarget(StorageTargetProgressUpdate update)
        {
            ArgumentNullException.ThrowIfNull(update);
            if (reporter is not IUploadStorageProgress)
            {
                return;
            }

            lock (_gate)
            {
                if (_stopped || token.IsCancellationRequested)
                {
                    return;
                }

                var isLifecycleEvent = update.Status != UploadStorageTargetStatus.InProgress || update.Bytes == 0;
                if (!isLifecycleEvent
                    && _targetState.TryGetValue(update.TargetName, out var prev)
                    && (update.Bytes <= prev.LastBytes
                        || (prev.LastTimestamp != 0
                            && Stopwatch.GetElapsedTime(prev.LastTimestamp) < TimeSpan.FromMilliseconds(250))))
                {
                    return;
                }

                _targetState[update.TargetName] = (update.Bytes, Stopwatch.GetTimestamp());

                var fileUpdate = new UploadStorageTargetProgress(
                    number,
                    update.TargetName,
                    update.Status,
                    update.Bytes,
                    update.TotalBytes,
                    update.AggregatedAverageBytes,
                    update.Error);

                var previous = _pendingTarget;
                _pendingTarget = ChainTargetReportAsync(previous, fileUpdate);
            }
        }

        private async Task ReportTransferAsync(long bytes)
        {
            await ReportAsync(reporter, new(UploadStage.Storing, number, confirmed + bytes, total), token)
                .ConfigureAwait(false);
            await ReportFileAsync(
                reporter,
                new(number, UploadStage.Storing, UploadFileStageStatus.InProgress, bytes, length),
                token).ConfigureAwait(false);
        }

        private async Task ChainTargetReportAsync(
            Task previous,
            UploadStorageTargetProgress update)
        {
            await previous.ConfigureAwait(false);
            await ReportStorageTargetAsync(reporter, update, token).ConfigureAwait(false);
        }

        public Task StopAsync()
        {
            Task aggregate;
            Task targets;
            lock (_gate)
            {
                _stopped = true;
                aggregate = _pending;
                targets = _pendingTarget;
            }

            return Task.WhenAll(aggregate, targets);
        }
    }

    private static void RequireClean(
        ScanVerdict verdict,
        UploadScanResult? scanResult = null)
    {
        switch (verdict)
        {
            case ScanVerdict.Clean:
                return;
            case ScanVerdict.Infected:
                throw new UploadRejectedException(
                    UploadError.Malware,
                    "The file was rejected by the malware scanner.")
                {
                    ScanResult = scanResult,
                };
            case ScanVerdict.Incomplete:
                throw new UploadRejectedException(
                    UploadError.ScanIncomplete,
                    "The malware scanner could not fully scan the file.")
                {
                    ScanResult = scanResult,
                };
            default:
                throw new UploadRejectedException(
                    UploadError.ScannerUnavailable,
                    "The malware scanner did not return a verdict.")
                {
                    ScanResult = scanResult,
                };
        }
    }
}
