using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

/// <summary>
/// Mode 2A hosted <see cref="BackgroundService"/> responsible solely for startup job recovery
/// and concurrent bounded consumption from <see cref="IAsyncUploadQueueReader"/>, delegating
/// per-job execution to <see cref="IUploadJobProcessor"/>.
/// </summary>
public sealed class UploadProcessingWorker(
    IUploadJobProcessor jobProcessor,
    IUploadJobQueryStore jobQueryStore,
    IAsyncUploadQueue queue,
    AsyncUploadProcessingOptions? options = null,
    ILogger<UploadProcessingWorker>? logger = null) : BackgroundService
{
    private readonly IUploadJobProcessor _jobProcessor =
        jobProcessor ?? throw new ArgumentNullException(nameof(jobProcessor));

    private readonly IUploadJobQueryStore _jobQueryStore =
        jobQueryStore ?? throw new ArgumentNullException(nameof(jobQueryStore));

    private readonly IAsyncUploadQueueWriter _queueWriter = queue ?? throw new ArgumentNullException(nameof(queue));
    private readonly IAsyncUploadQueueReader _queueReader = queue;
    private readonly AsyncUploadProcessingOptions _options = options ?? new AsyncUploadProcessingOptions();
    private readonly ILogger<UploadProcessingWorker> _logger = logger ?? NullLogger<UploadProcessingWorker>.Instance;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.RecoverPendingJobsOnStartup)
        {
            var pending = await _jobQueryStore.ListByStatusAsync(UploadJobStatus.PendingScan, 1000, stoppingToken)
                .ConfigureAwait(false);
            for (var i = 0; i < pending.Count; i++)
            {
                if (pending[i].Mode == UploadJobMode.DeferredWorker)
                {
                    _queueWriter.TryEnqueue(pending[i].JobId);
                }
            }
        }

        var workerCount = Math.Max(1, _options.MaxConcurrentWorkers);
        if (workerCount == 1)
        {
            await ConsumeLoopAsync(stoppingToken).ConfigureAwait(false);
            return;
        }

        var workers = new Task[workerCount];
        for (var i = 0; i < workerCount; i++)
        {
            workers[i] = ConsumeLoopAsync(stoppingToken);
        }

        await Task.WhenAll(workers).ConfigureAwait(false);
    }

    /// <summary>Processes a single queued job end-to-end by delegating to <see cref="IUploadJobProcessor"/>.</summary>
    public Task ProcessJobAsync(
        Guid jobId,
        CancellationToken hostStoppingToken) =>
        _jobProcessor.ProcessJobAsync(jobId, hostStoppingToken);

    private async Task ConsumeLoopAsync(CancellationToken stoppingToken)
    {
        await foreach (var jobId in _queueReader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await _jobProcessor.ProcessJobAsync(jobId, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled exception while processing queued upload job {JobId}.", jobId);
            }
        }
    }
}
