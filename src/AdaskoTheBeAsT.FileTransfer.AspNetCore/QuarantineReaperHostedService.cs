using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

/// <summary>Executes expiration sweeps over abandoned quarantined upload jobs.</summary>
public interface IQuarantineReaper
{
    Task<int> SweepOnceAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Periodically sweeps non-terminal quarantined upload jobs whose <see cref="UploadJob.ExpiresAtUtc"/> has elapsed,
/// atomically marks them <see cref="UploadJobStatus.Expired"/>, and deletes orphaned quarantine objects.
/// </summary>
public sealed class QuarantineReaperHostedService(
    IUploadExecutionScopeFactory scopeFactory,
    IUploadJobStore jobStore,
    IQuarantineCleanupService? quarantineCleanup = null,
    IUploadJobEventNotifier? eventNotifier = null,
    IUploadProgressNotifier? progressNotifier = null,
    TimeProvider? timeProvider = null,
    AsyncUploadProcessingOptions? options = null,
    ILogger<QuarantineReaperHostedService>? logger = null) : BackgroundService, IQuarantineReaper
{
    private readonly IUploadExecutionScopeFactory _scopeFactory =
        scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));

    private readonly IUploadJobStore _jobStore = jobStore ?? throw new ArgumentNullException(nameof(jobStore));

    private readonly IQuarantineCleanupService _quarantineCleanup =
        quarantineCleanup ?? DefaultQuarantineCleanupService.Instance;

    private readonly IUploadJobEventNotifier _eventNotifier =
        eventNotifier ?? new DefaultUploadJobEventNotifier();

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly AsyncUploadProcessingOptions _options = options ?? new AsyncUploadProcessingOptions();

    private readonly ILogger<QuarantineReaperHostedService> _logger =
        logger ?? NullLogger<QuarantineReaperHostedService>.Instance;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = _options.QuarantineReaperInterval <= TimeSpan.Zero
            ? TimeSpan.FromMinutes(5)
            : _options.QuarantineReaperInterval;

        using var timer = new PeriodicTimer(interval, _timeProvider);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SweepOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Quarantine reaper sweep encountered an error.");
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    /// <inheritdoc />
    public async Task<int> SweepOnceAsync(CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var batchSize = Math.Max(1, _options.QuarantineReaperBatchSize);
        var expired = await _jobStore.ListExpiredAsync(now, batchSize, cancellationToken).ConfigureAwait(false);
        if (expired.Count == 0)
        {
            return 0;
        }

        var reaped = 0;
        using var scope = _scopeFactory.CreateScope();

        for (var i = 0; i < expired.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var job = expired[i];
            var expiredJob = job with
            {
                Status = UploadJobStatus.Expired,
                UpdatedAtUtc = now,
                ErrorCode = "QuarantineExpired",
                ErrorMessage = "Quarantined upload expired before scanning completed.",
            };

            var transitioned = await _jobStore.TryTransitionAsync(
                job.JobId,
                job.Status,
                expiredJob,
                cancellationToken).ConfigureAwait(false);
            if (!transitioned)
            {
                continue;
            }

            if (scope.GetUploadStorageOrDefault(job.QuarantineTargetName) is { } quarantineStorage)
            {
                await _quarantineCleanup.DeleteBestEffortAsync(
                    quarantineStorage,
                    job.Files,
                    cancellationToken: CancellationToken.None).ConfigureAwait(false);
            }

            reaped++;
            FileTransferTelemetry.RecordQuarantineReaped();

            if (progressNotifier is not null)
            {
                await UploadPipeline.ReportAsync(
                    progressNotifier.ForUser(job.OwnerId, job.JobId),
                    new UploadProgress(UploadStage.Failed),
                    CancellationToken.None).ConfigureAwait(false);
            }

            await _eventNotifier.NotifyBestEffortAsync(
                expiredJob,
                UploadEventType.QuarantineExpired,
                CancellationToken.None).ConfigureAwait(false);
        }

        return reaped;
    }
}
