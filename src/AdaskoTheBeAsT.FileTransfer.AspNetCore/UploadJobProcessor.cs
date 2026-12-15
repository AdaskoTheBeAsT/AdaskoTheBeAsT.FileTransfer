using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

/// <summary>Executes a single queued Mode 2A <see cref="UploadJob"/> through scanning, promotion, cleanup, and notification.</summary>
public interface IUploadJobProcessor
{
    Task ProcessJobAsync(
        Guid jobId,
        CancellationToken hostStoppingToken);
}

/// <summary>Default Mode 2A <see cref="IUploadJobProcessor"/> coordinating quarantine scanning, promotion, cleanup, progress, and events.</summary>
public sealed class DefaultUploadJobProcessor(
    IUploadExecutionScopeFactory scopeFactory,
    IUploadJobStore jobStore,
    IUploadPromotionService promotionService,
    IUploadJobCancellationRegistry cancellationRegistry,
    IUploadJobRuntimeServices? runtimeServices = null,
    ILogger<DefaultUploadJobProcessor>? logger = null) : IUploadJobProcessor
{
    private const string Mode2ATag = "mode2a";

    private readonly IUploadExecutionScopeFactory _scopeFactory =
        scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));

    private readonly IUploadJobStore _jobStore = jobStore ?? throw new ArgumentNullException(nameof(jobStore));

    private readonly IUploadPromotionService _promotionService =
        promotionService ?? throw new ArgumentNullException(nameof(promotionService));

    private readonly IUploadJobCancellationRegistry _cancellationRegistry =
        cancellationRegistry ?? throw new ArgumentNullException(nameof(cancellationRegistry));

    private readonly IQuarantineCleanupService _quarantineCleanup =
        (runtimeServices ?? DefaultUploadJobRuntimeServices.Default).QuarantineCleanup;

    private readonly IUploadJobEventNotifier _eventNotifier =
        (runtimeServices ?? DefaultUploadJobRuntimeServices.Default).EventNotifier;

    private readonly IUploadProgressNotifier? _progressNotifier =
        (runtimeServices ?? DefaultUploadJobRuntimeServices.Default).ProgressNotifier;

    private readonly TimeProvider _timeProvider =
        (runtimeServices ?? DefaultUploadJobRuntimeServices.Default).TimeProvider;

    private readonly ILogger<DefaultUploadJobProcessor> _logger =
        logger ?? NullLogger<DefaultUploadJobProcessor>.Instance;

    public async Task ProcessJobAsync(
        Guid jobId,
        CancellationToken hostStoppingToken)
    {
        var scanningJob = await TryClaimJobForScanningAsync(jobId, hostStoppingToken).ConfigureAwait(false);
        if (scanningJob is null)
        {
            return;
        }

        using var jobCts = _cancellationRegistry.Register(jobId, hostStoppingToken);
        var token = jobCts.Token;
        var progress = _progressNotifier?.ForUser(scanningJob.OwnerId, scanningJob.JobId);
        var startTs = Stopwatch.GetTimestamp();
        using var activity = FileTransferTelemetry.StartUploadActivity("FileTransfer.AsyncWorker.Process", Mode2ATag);
        activity?.SetTag("filetransfer.job_id", jobId.ToString("D"));

        using var scope = _scopeFactory.CreateScope();
        var pipeline = scope.GetRequiredPipeline(scanningJob.PipelineName);
        var storages = new JobStorages(
            scope.GetRequiredUploadStorage(scanningJob.QuarantineTargetName),
            scope.GetDownloadStorageOrDefault(scanningJob.QuarantineTargetName),
            scope.GetRequiredUploadStorage(scanningJob.DestinationTargetName));

        try
        {
            var (scannedFiles, nonCleanVerdict) = await ScanJobFilesAsync(
                scanningJob,
                pipeline.Scanner,
                storages.QuarantineDownload,
                progress,
                token).ConfigureAwait(false);

            if (nonCleanVerdict.HasValue)
            {
                await HandleNonCleanJobAsync(
                    scanningJob,
                    scannedFiles,
                    nonCleanVerdict.Value,
                    storages.QuarantineUpload,
                    progress,
                    startTs).ConfigureAwait(false);
                return;
            }

            await PromoteAndCompleteJobAsync(scanningJob, scannedFiles, storages, progress, startTs, token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested &&
                                                 !hostStoppingToken.IsCancellationRequested)
        {
            await HandleCanceledJobAsync(scanningJob, storages.QuarantineUpload, progress, startTs)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !hostStoppingToken.IsCancellationRequested)
        {
            await HandleFailedJobAsync(scanningJob, ex, storages.QuarantineUpload, progress, startTs)
                .ConfigureAwait(false);
        }
        finally
        {
            _cancellationRegistry.Unregister(jobId, jobCts);
        }
    }

    private async Task<UploadJob?> TryClaimJobForScanningAsync(
        Guid jobId,
        CancellationToken hostStoppingToken)
    {
        var initial = await _jobStore.GetAsync(jobId, hostStoppingToken).ConfigureAwait(false);
        if (initial is null || initial.Status != UploadJobStatus.PendingScan)
        {
            return null;
        }

        var scanningJob = initial with
        {
            Status = UploadJobStatus.Scanning,
            UpdatedAtUtc = _timeProvider.GetUtcNow(),
        };
        var claimed = await _jobStore.TryTransitionAsync(
            jobId,
            UploadJobStatus.PendingScan,
            scanningJob,
            hostStoppingToken).ConfigureAwait(false);
        return claimed ? scanningJob : null;
    }

    private static async Task<(List<UploadJobFile> ScannedFiles, ScanVerdict? NonCleanVerdict)> ScanJobFilesAsync(
        UploadJob scanningJob,
        IUploadScanner scanner,
        IDownloadStorage? quarantineDownload,
        IUploadProgress? progress,
        CancellationToken token)
    {
        var scannedFiles = new List<UploadJobFile>(scanningJob.Files.Count);
        for (var i = 0; i < scanningJob.Files.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var item = scanningJob.Files[i];
            var fileNumber = i + 1;

            await UploadPipeline.ReportAsync(
                progress,
                new UploadProgress(UploadStage.Scanning, fileNumber, TotalBytes: item.File.Length),
                token).ConfigureAwait(false);
            await UploadPipeline.ReportFileAsync(
                progress,
                new UploadFileProgress(fileNumber, UploadStage.Scanning, UploadFileStageStatus.InProgress),
                token).ConfigureAwait(false);

            var (verdict, scannerDetail, engineVerdicts) = await ScanQuarantinedFileAsync(
                scanner,
                quarantineDownload,
                item,
                token).ConfigureAwait(false);

            scannedFiles.Add(
                item with
                {
                    Verdict = verdict,
                    ScannerDetail = scannerDetail ?? item.ScannerDetail,
                    EngineVerdicts = engineVerdicts ?? item.EngineVerdicts,
                });
            await UploadPipeline.ReportFileAsync(
                progress,
                new UploadFileProgress(fileNumber, UploadStage.Scanning, UploadFileStageStatus.Completed),
                token).ConfigureAwait(false);

            if (verdict != ScanVerdict.Clean)
            {
                return (scannedFiles, verdict);
            }
        }

        return (scannedFiles, null);
    }

    private async Task PromoteAndCompleteJobAsync(
        UploadJob scanningJob,
        List<UploadJobFile> scannedFiles,
        JobStorages storages,
        IUploadProgress? progress,
        long startTs,
        CancellationToken token)
    {
        var promotingJob = scanningJob with
        {
            Status = UploadJobStatus.Promoting,
            Files = scannedFiles,
            UpdatedAtUtc = _timeProvider.GetUtcNow(),
        };
        var enteredPromoting = await _jobStore.TryTransitionAsync(
            scanningJob.JobId,
            UploadJobStatus.Scanning,
            promotingJob,
            token).ConfigureAwait(false);
        if (!enteredPromoting)
        {
            return;
        }

        await _eventNotifier.NotifyBestEffortAsync(
                promotingJob,
                UploadEventType.ScanCompleted,
                CancellationToken.None)
            .ConfigureAwait(false);

        var promotedFiles = await _promotionService.PromoteBatchAsync(
            promotingJob,
            storages.QuarantineUpload,
            storages.QuarantineDownload,
            storages.DestinationUpload,
            progress,
            token).ConfigureAwait(false);

        var completedJob = promotingJob with
        {
            Status = UploadJobStatus.Completed,
            Files = promotedFiles,
            UpdatedAtUtc = _timeProvider.GetUtcNow(),
        };
        var transitioned = await _jobStore.TryTransitionAsync(
            scanningJob.JobId,
            UploadJobStatus.Promoting,
            completedJob,
            CancellationToken.None).ConfigureAwait(false);
        if (!transitioned)
        {
            return;
        }

        var totalBytes = promotedFiles.Sum(f => f.File.Length);
        FileTransferTelemetry.RecordUploadCompleted(
            Mode2ATag,
            "completed",
            Stopwatch.GetElapsedTime(startTs).TotalMilliseconds,
            totalBytes);
        await UploadPipeline.ReportAsync(
                progress,
                new UploadProgress(UploadStage.Completed),
                CancellationToken.None)
            .ConfigureAwait(false);
        await _eventNotifier.NotifyBestEffortAsync(
                completedJob,
                UploadEventType.UploadPromoted,
                CancellationToken.None)
            .ConfigureAwait(false);
    }

    private async Task HandleCanceledJobAsync(
        UploadJob scanningJob,
        IUploadStorage quarantineUpload,
        IUploadProgress? progress,
        long startTs)
    {
        await _quarantineCleanup.DeleteBestEffortAsync(
                quarantineUpload,
                scanningJob.Files,
                cancellationToken: CancellationToken.None)
            .ConfigureAwait(false);
        var canceledJob = scanningJob with
        {
            Status = UploadJobStatus.Canceled,
            UpdatedAtUtc = _timeProvider.GetUtcNow(),
            ErrorCode = "Canceled",
            ErrorMessage = "Upload job was canceled.",
        };
        var updated = await _jobStore.TryUpdateAsync(
            scanningJob.JobId,
            current => current.IsTerminal ? null : canceledJob,
            CancellationToken.None).ConfigureAwait(false);
        if (updated is null)
        {
            return;
        }

        FileTransferTelemetry.RecordUploadCompleted(
            Mode2ATag,
            "canceled",
            Stopwatch.GetElapsedTime(startTs).TotalMilliseconds);
        await UploadPipeline.ReportAsync(progress, new UploadProgress(UploadStage.Canceled), CancellationToken.None)
            .ConfigureAwait(false);
        await _eventNotifier.NotifyBestEffortAsync(
                canceledJob,
                UploadEventType.UploadCanceled,
                CancellationToken.None)
            .ConfigureAwait(false);
    }

    private async Task HandleFailedJobAsync(
        UploadJob scanningJob,
        Exception ex,
        IUploadStorage quarantineUpload,
        IUploadProgress? progress,
        long startTs)
    {
        _logger.LogError(ex, "Mode 2A worker failed while processing upload job {JobId}.", scanningJob.JobId);
        await _quarantineCleanup.DeleteBestEffortAsync(
                quarantineUpload,
                scanningJob.Files,
                cancellationToken: CancellationToken.None)
            .ConfigureAwait(false);
        var failedJob = scanningJob with
        {
            Status = UploadJobStatus.Failed,
            UpdatedAtUtc = _timeProvider.GetUtcNow(),
            ErrorCode = ex is UploadRejectedException rejected ? rejected.Error.ToString() : "ProcessingFailed",
            ErrorMessage = ex.Message,
        };
        var updated = await _jobStore.TryUpdateAsync(
            scanningJob.JobId,
            current => current.IsTerminal ? null : failedJob,
            CancellationToken.None).ConfigureAwait(false);
        if (updated is null)
        {
            return;
        }

        FileTransferTelemetry.RecordUploadCompleted(
            Mode2ATag,
            "failed",
            Stopwatch.GetElapsedTime(startTs).TotalMilliseconds);
        await UploadPipeline.ReportAsync(progress, new UploadProgress(UploadStage.Failed), CancellationToken.None)
            .ConfigureAwait(false);
        await _eventNotifier.NotifyBestEffortAsync(failedJob, UploadEventType.UploadFailed, CancellationToken.None)
            .ConfigureAwait(false);
    }

    private readonly record struct JobStorages(
        IUploadStorage QuarantineUpload,
        IDownloadStorage? QuarantineDownload,
        IUploadStorage DestinationUpload);

    private static async Task<(ScanVerdict Verdict, string? ScannerDetail, IReadOnlyDictionary<string, ScanVerdict>?
            EngineVerdicts)>
        ScanQuarantinedFileAsync(
            IUploadScanner scanner,
            IDownloadStorage? quarantineDownload,
            UploadJobFile item,
            CancellationToken cancellationToken)
    {
        if (quarantineDownload is null)
        {
            throw new InvalidOperationException(
                "Mode 2A worker requires an IDownloadStorage registered under the QuarantineTargetName.");
        }

        var scanStart = Stopwatch.GetTimestamp();
        await using var download = await quarantineDownload.OpenReadAsync(
            new DownloadRequest(item.QuarantineReceipt.Id, IfMatch: item.QuarantineReceipt.Version),
            cancellationToken).ConfigureAwait(false);

        if (download.Length != item.File.Length)
        {
            FileTransferTelemetry.RecordScan(
                scanner.GetType().Name,
                "quarantine_stream",
                ScanVerdict.Incomplete,
                Stopwatch.GetElapsedTime(scanStart).TotalMilliseconds);
            return (ScanVerdict.Incomplete, "Quarantine file length mismatch.", null);
        }

        if (scanner is IDetailedUploadScanner detailedScanner)
        {
            var detailed = await detailedScanner
                .ScanDetailedAsync(download.Content, item.File.Length, cancellationToken)
                .ConfigureAwait(false);
            var detailedVerdict = detailed?.Verdict ?? ScanVerdict.Unavailable;
            FileTransferTelemetry.RecordScan(
                scanner.GetType().Name,
                "quarantine_stream",
                detailedVerdict,
                Stopwatch.GetElapsedTime(scanStart).TotalMilliseconds);

            Dictionary<string, ScanVerdict>? engineMap = null;
            var engines = detailed?.EffectiveEngines;
            if (engines is { Count: > 0 })
            {
                engineMap = new Dictionary<string, ScanVerdict>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < engines.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(engines[i].EngineName))
                    {
                        engineMap[engines[i].EngineName] = engines[i].Verdict;
                    }
                }
            }

            return (detailedVerdict, detailed?.FormatSummary(), engineMap is { Count: > 0 } ? engineMap : null);
        }

        var verdict = await scanner.ScanAsync(download.Content, item.File.Length, cancellationToken)
            .ConfigureAwait(false);
        FileTransferTelemetry.RecordScan(
            scanner.GetType().Name,
            "quarantine_stream",
            verdict,
            Stopwatch.GetElapsedTime(scanStart).TotalMilliseconds);
        return (verdict, null, null);
    }

    private async Task HandleNonCleanJobAsync(
        UploadJob scanningJob,
        IReadOnlyList<UploadJobFile> scannedFiles,
        ScanVerdict verdict,
        IUploadStorage quarantineUpload,
        IUploadProgress? progress,
        long startTs)
    {
        await _quarantineCleanup.DeleteBestEffortAsync(
                quarantineUpload,
                scanningJob.Files,
                cancellationToken: CancellationToken.None)
            .ConfigureAwait(false);

        var isRejected = verdict is ScanVerdict.Infected or ScanVerdict.Incomplete;
        var terminalStatus = isRejected ? UploadJobStatus.Rejected : UploadJobStatus.Failed;
        var errorCode = verdict switch
        {
            ScanVerdict.Infected => nameof(UploadError.Malware),
            ScanVerdict.Incomplete => nameof(UploadError.ScanIncomplete),
            _ => nameof(UploadError.ScannerUnavailable),
        };
        var errorMessage = verdict switch
        {
            ScanVerdict.Infected => "The file was rejected by the malware scanner.",
            ScanVerdict.Incomplete => "The malware scanner could not fully scan the file.",
            _ => "The malware scanner did not return a verdict.",
        };

        var updated = scanningJob with
        {
            Status = terminalStatus,
            Files = scannedFiles,
            UpdatedAtUtc = _timeProvider.GetUtcNow(),
            ErrorCode = errorCode,
            ErrorMessage = errorMessage,
        };
        var transitioned = await _jobStore.TryTransitionAsync(
            scanningJob.JobId,
            UploadJobStatus.Scanning,
            updated,
            CancellationToken.None).ConfigureAwait(false);
        if (!transitioned)
        {
            return;
        }

        FileTransferTelemetry.RecordUploadCompleted(
            Mode2ATag,
            terminalStatus.ToString().ToLowerInvariant(),
            Stopwatch.GetElapsedTime(startTs).TotalMilliseconds);

        var stage = isRejected ? UploadStage.Rejected : UploadStage.Failed;
        await UploadPipeline.ReportAsync(progress, new UploadProgress(stage), CancellationToken.None)
            .ConfigureAwait(false);
        await _eventNotifier.NotifyBestEffortAsync(
            updated,
            isRejected ? UploadEventType.UploadRejected : UploadEventType.UploadFailed,
            CancellationToken.None).ConfigureAwait(false);
    }
}
