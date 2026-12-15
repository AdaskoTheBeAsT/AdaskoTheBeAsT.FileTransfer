using System.Diagnostics;
using AdaskoTheBeAsT.FileScan.Contracts;
using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using FileTransferScanVerdict = AdaskoTheBeAsT.FileTransfer.ScanVerdict;

namespace AdaskoTheBeAsT.FileTransfer.AsyncScan;

/// <summary>Outcome produced by <see cref="IFileScanVerdictProcessor.ProcessVerdictAsync"/>.</summary>
public enum VerdictProcessingOutcome
{
    IgnoredUnknownJob,
    IgnoredAlreadyTerminal,
    IgnoredUnknownObject,
    AwaitingMoreVerdicts,
    Promoted,
    Rejected,
    Failed,
}

/// <summary>Contract for reconciling external Mode 2B/3 <see cref="ScanJobResult"/> verdicts against tracked <see cref="UploadJob"/> state.</summary>
public interface IFileScanVerdictProcessor
{
    Task<VerdictProcessingOutcome> ProcessVerdictAsync(
        ScanJobResult result,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Orchestrates Mode 2B / Mode 3 <see cref="ScanJobResult"/> verdict reconciliation, delegating TOCTOU and quorum
/// evaluation to <see cref="IVerdictEvaluator"/>, promotion to <see cref="IUploadPromotionService"/>, quarantine
/// deletion to <see cref="IQuarantineCleanupService"/>, progress reporting to <see cref="IUploadProgressNotifier"/>,
/// and domain event emission to <see cref="IUploadJobEventNotifier"/>.
/// </summary>
public sealed class FileScanVerdictProcessor(
    IUploadExecutionScopeFactory scopeFactory,
    IUploadJobStore jobStore,
    IUploadPromotionService promotionService,
    IVerdictEvaluator? verdictEvaluator = null,
    IUploadJobRuntimeServices? runtimeServices = null,
    ILogger<FileScanVerdictProcessor>? logger = null) : IFileScanVerdictProcessor
{
    private const string Mode2BTag = "mode2b";

    private readonly IUploadExecutionScopeFactory _scopeFactory =
        scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));

    private readonly IUploadJobStore _jobStore = jobStore ?? throw new ArgumentNullException(nameof(jobStore));

    private readonly IUploadPromotionService _promotionService =
        promotionService ?? throw new ArgumentNullException(nameof(promotionService));

    private readonly IVerdictEvaluator _verdictEvaluator = verdictEvaluator ?? DefaultVerdictEvaluator.Instance;

    private readonly IQuarantineCleanupService _quarantineCleanup =
        (runtimeServices ?? DefaultUploadJobRuntimeServices.Default).QuarantineCleanup;

    private readonly IUploadJobEventNotifier _eventNotifier =
        (runtimeServices ?? DefaultUploadJobRuntimeServices.Default).EventNotifier;

    private readonly IUploadProgressNotifier? _progressNotifier =
        (runtimeServices ?? DefaultUploadJobRuntimeServices.Default).ProgressNotifier;

    private readonly TimeProvider _timeProvider =
        (runtimeServices ?? DefaultUploadJobRuntimeServices.Default).TimeProvider;

    private readonly ILogger<FileScanVerdictProcessor>
        _logger = logger ?? NullLogger<FileScanVerdictProcessor>.Instance;

    public async Task<VerdictProcessingOutcome> ProcessVerdictAsync(
        ScanJobResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (!Guid.TryParse(result.JobId, out var jobId) || jobId == Guid.Empty)
        {
            return VerdictProcessingOutcome.IgnoredUnknownJob;
        }

        var existing = await _jobStore.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return VerdictProcessingOutcome.IgnoredUnknownJob;
        }

        if (existing.IsTerminal)
        {
            return VerdictProcessingOutcome.IgnoredAlreadyTerminal;
        }

        var startTs = Stopwatch.GetTimestamp();
        using var activity = FileTransferTelemetry.StartUploadActivity(
            "FileTransfer.AsyncScan.ProcessVerdict",
            Mode2BTag);
        activity?.SetTag("filetransfer.job_id", jobId.ToString("D"));
        activity?.SetTag("filescan.verdict", result.Verdict.ToString());

        var state = new VerdictTransitionState();
        var updatedJob = await _jobStore.TryUpdateAsync(
            jobId,
            current => ApplyVerdictTransition(current, result, state),
            cancellationToken).ConfigureAwait(false);

        if (updatedJob is null)
        {
            return await ResolveIgnoredOutcomeAsync(jobId, state.ObjectFound, cancellationToken).ConfigureAwait(false);
        }

        var progress = _progressNotifier?.ForUser(updatedJob.OwnerId, updatedJob.JobId);

        if (state.TransitionedTerminal is not null)
        {
            return await FinalizeTerminalVerdictAsync(state.TransitionedTerminal, progress, startTs)
                .ConfigureAwait(false);
        }

        if (!state.WonPromotion)
        {
            await UploadPipeline.ReportAsync(
                progress,
                new UploadProgress(UploadStage.Scanning),
                CancellationToken.None).ConfigureAwait(false);
            return VerdictProcessingOutcome.AwaitingMoreVerdicts;
        }

        // We won the exclusive CAS transition to Promoting; emit ScanCompleted and promote the batch.
        await _eventNotifier.NotifyBestEffortAsync(updatedJob, UploadEventType.ScanCompleted, CancellationToken.None)
            .ConfigureAwait(false);
        return await PromoteBatchAndFinalizeAsync(updatedJob, progress, startTs, cancellationToken)
            .ConfigureAwait(false);
    }

    private UploadJob? ApplyVerdictTransition(
        UploadJob current,
        ScanJobResult result,
        VerdictTransitionState state)
    {
        state.Reset();

        if (current.IsTerminal || current.Status == UploadJobStatus.Promoting)
        {
            return null;
        }

        var fileIndex = FindFileIndex(current.Files, result.ObjectKey);
        if (fileIndex < 0)
        {
            return null;
        }

        state.ObjectFound = true;
        var targetFile = current.Files[fileIndex];
        var evaluation = _verdictEvaluator.Evaluate(current, targetFile, result);
        var nextFiles = ReplaceEvaluatedFile(current.Files, fileIndex, targetFile, evaluation);
        var now = _timeProvider.GetUtcNow();

        // Immediate fail-closed rejection/failure on any non-clean verdict.
        if (evaluation.EffectiveVerdict is FileTransferScanVerdict.Infected
            or FileTransferScanVerdict.Incomplete
            or FileTransferScanVerdict.Unavailable)
        {
            var isRejected = evaluation.EffectiveVerdict.Value is FileTransferScanVerdict.Infected
                or FileTransferScanVerdict.Incomplete;
            var terminal = current with
            {
                Status = isRejected ? UploadJobStatus.Rejected : UploadJobStatus.Failed,
                Files = nextFiles,
                UpdatedAtUtc = now,
                ErrorCode = _verdictEvaluator.MapErrorCode(evaluation.EffectiveVerdict.Value),
                ErrorMessage = evaluation.Detail ??
                               _verdictEvaluator.MapErrorMessage(evaluation.EffectiveVerdict.Value),
            };
            state.TransitionedTerminal = terminal;
            return terminal;
        }

        // Check if every file in the batch has reached Clean across ExpectedEngineCount engines.
        if (Array.TrueForAll(nextFiles, static file => file.Verdict == FileTransferScanVerdict.Clean))
        {
            state.WonPromotion = true;
            return current with
            {
                Status = UploadJobStatus.Promoting,
                Files = nextFiles,
                UpdatedAtUtc = now,
            };
        }

        return current with
        {
            Status = UploadJobStatus.Scanning,
            Files = nextFiles,
            UpdatedAtUtc = now,
        };
    }

    private static UploadJobFile[] ReplaceEvaluatedFile(
        IReadOnlyList<UploadJobFile> files,
        int fileIndex,
        UploadJobFile targetFile,
        FileVerdictEvaluation evaluation)
    {
        var nextFiles = new UploadJobFile[files.Count];
        for (var i = 0; i < files.Count; i++)
        {
            nextFiles[i] = i == fileIndex
                ? targetFile with
                {
                    Verdict = evaluation.EffectiveVerdict,
                    ScannerDetail = evaluation.Detail ?? targetFile.ScannerDetail,
                    EngineVerdicts = evaluation.MergedEngines,
                }
                : files[i];
        }

        return nextFiles;
    }

    private async Task<VerdictProcessingOutcome> ResolveIgnoredOutcomeAsync(
        Guid jobId,
        bool objectFound,
        CancellationToken cancellationToken)
    {
        var latest = await _jobStore.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (latest is null)
        {
            return VerdictProcessingOutcome.IgnoredUnknownJob;
        }

        if (latest.IsTerminal || latest.Status == UploadJobStatus.Promoting)
        {
            return VerdictProcessingOutcome.IgnoredAlreadyTerminal;
        }

        return objectFound
            ? VerdictProcessingOutcome.IgnoredAlreadyTerminal
            : VerdictProcessingOutcome.IgnoredUnknownObject;
    }

    private async Task<VerdictProcessingOutcome> FinalizeTerminalVerdictAsync(
        UploadJob transitionedTerminal,
        IUploadProgress? progress,
        long startTs)
    {
        using var scope = _scopeFactory.CreateScope();
        if (scope.GetUploadStorageOrDefault(transitionedTerminal.QuarantineTargetName) is { } quarantineUpload)
        {
            await _quarantineCleanup.DeleteBestEffortAsync(
                quarantineUpload,
                transitionedTerminal.Files,
                cancellationToken: CancellationToken.None).ConfigureAwait(false);
        }

        var isRejected = transitionedTerminal.Status == UploadJobStatus.Rejected;
        FileTransferTelemetry.RecordUploadCompleted(
            Mode2BTag,
            transitionedTerminal.Status.ToString().ToLowerInvariant(),
            Stopwatch.GetElapsedTime(startTs).TotalMilliseconds);

        await UploadPipeline.ReportAsync(
            progress,
            new UploadProgress(isRejected ? UploadStage.Rejected : UploadStage.Failed),
            CancellationToken.None).ConfigureAwait(false);
        await _eventNotifier.NotifyBestEffortAsync(
            transitionedTerminal,
            isRejected ? UploadEventType.UploadRejected : UploadEventType.UploadFailed,
            CancellationToken.None).ConfigureAwait(false);

        return isRejected ? VerdictProcessingOutcome.Rejected : VerdictProcessingOutcome.Failed;
    }

    private sealed class VerdictTransitionState
    {
        public bool ObjectFound { get; set; }
        public bool WonPromotion { get; set; }
        public UploadJob? TransitionedTerminal { get; set; }

        public void Reset()
        {
            ObjectFound = false;
            WonPromotion = false;
            TransitionedTerminal = null;
        }
    }

    private async Task<VerdictProcessingOutcome> PromoteBatchAndFinalizeAsync(
        UploadJob promotingJob,
        IUploadProgress? progress,
        long startTs,
        CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var quarantineUpload = scope.GetRequiredUploadStorage(promotingJob.QuarantineTargetName);
        var quarantineDownload = scope.GetDownloadStorageOrDefault(promotingJob.QuarantineTargetName);
        var destinationUpload = scope.GetRequiredUploadStorage(promotingJob.DestinationTargetName);

        try
        {
            var promotedFiles = await _promotionService.PromoteBatchAsync(
                promotingJob,
                quarantineUpload,
                quarantineDownload,
                destinationUpload,
                progress,
                cancellationToken).ConfigureAwait(false);

            var completedJob = promotingJob with
            {
                Status = UploadJobStatus.Completed,
                Files = promotedFiles,
                UpdatedAtUtc = _timeProvider.GetUtcNow(),
            };
            var transitioned = await _jobStore.TryTransitionAsync(
                promotingJob.JobId,
                UploadJobStatus.Promoting,
                completedJob,
                CancellationToken.None).ConfigureAwait(false);
            if (!transitioned)
            {
                return VerdictProcessingOutcome.IgnoredAlreadyTerminal;
            }

            var totalBytes = promotedFiles.Sum(f => f.File.Length);
            FileTransferTelemetry.RecordUploadCompleted(
                Mode2BTag,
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
            return VerdictProcessingOutcome.Promoted;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Mode 2B promotion failed for upload job {JobId}.", promotingJob.JobId);
            await _quarantineCleanup.DeleteBestEffortAsync(
                quarantineUpload,
                promotingJob.Files,
                cancellationToken: CancellationToken.None).ConfigureAwait(false);

            var failedJob = promotingJob with
            {
                Status = UploadJobStatus.Failed,
                UpdatedAtUtc = _timeProvider.GetUtcNow(),
                ErrorCode = ex is UploadRejectedException rejected ? rejected.Error.ToString() : "PromotionFailed",
                ErrorMessage = ex.Message,
            };
            var updated = await _jobStore.TryUpdateAsync(
                promotingJob.JobId,
                current => current.IsTerminal ? null : failedJob,
                CancellationToken.None).ConfigureAwait(false);
            if (updated is null)
            {
                return VerdictProcessingOutcome.IgnoredAlreadyTerminal;
            }

            FileTransferTelemetry.RecordUploadCompleted(
                Mode2BTag,
                "failed",
                Stopwatch.GetElapsedTime(startTs).TotalMilliseconds);
            await UploadPipeline.ReportAsync(progress, new UploadProgress(UploadStage.Failed), CancellationToken.None)
                .ConfigureAwait(false);
            await _eventNotifier.NotifyBestEffortAsync(failedJob, UploadEventType.UploadFailed, CancellationToken.None)
                .ConfigureAwait(false);
            return VerdictProcessingOutcome.Failed;
        }
    }

    private static int FindFileIndex(
        IReadOnlyList<UploadJobFile> files,
        string objectKey)
    {
        for (var i = 0; i < files.Count; i++)
        {
            if (string.Equals(files[i].QuarantineReceipt.Id, objectKey, StringComparison.Ordinal)
                || string.Equals(files[i].File.Key, objectKey, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }
}
