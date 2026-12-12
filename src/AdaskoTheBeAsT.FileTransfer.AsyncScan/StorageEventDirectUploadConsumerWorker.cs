using System.Text;
using AdaskoTheBeAsT.Messaging.Abstractions;
using AdaskoTheBeAsT.Storage.Abstractions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AdaskoTheBeAsT.FileTransfer.AsyncScan;

/// <summary>
/// Mode 3 hosted <see cref="BackgroundService"/> responsible solely for broker lease polling,
/// <see cref="StorageEventParser"/> deserialization, delegation to <see cref="IStorageEventDirectUploadHandler"/>,
/// and lease settlement (complete, abandon, or dead-letter).
/// </summary>
public sealed class StorageEventDirectUploadConsumerWorker(
    IStorageEventDirectUploadHandler handler,
    IMessageSourceResolver? sourceResolver = null,
    IMessageSource? directSource = null,
    StorageEventDirectUploadConsumerOptions? options = null,
    ILogger<StorageEventDirectUploadConsumerWorker>? logger = null) : BackgroundService
{
    private readonly IStorageEventDirectUploadHandler _handler =
        handler ?? throw new ArgumentNullException(nameof(handler));

    private readonly StorageEventDirectUploadConsumerOptions _options =
        options ?? new StorageEventDirectUploadConsumerOptions();

    private readonly ILogger<StorageEventDirectUploadConsumerWorker> _logger =
        logger ?? NullLogger<StorageEventDirectUploadConsumerWorker>.Instance;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var source = ResolveSource();
        var batchSize = Math.Max(1, _options.MaxBatchSize);
        var waitTime = _options.MaxWaitTime <= TimeSpan.Zero ? TimeSpan.FromSeconds(5) : _options.MaxWaitTime;
        var errorBackoff = _options.ErrorBackoff <= TimeSpan.Zero ? TimeSpan.FromSeconds(2) : _options.ErrorBackoff;

        while (!stoppingToken.IsCancellationRequested)
        {
            IReadOnlyList<IMessageLease> leases;
            try
            {
                leases = await source.ReceiveAsync(batchSize, waitTime, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error receiving storage events from source '{SourceName}'.", source.SourceName);
                try
                {
                    await Task.Delay(errorBackoff, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }

                continue;
            }

            for (var i = 0; i < leases.Count; i++)
            {
                await using var lease = leases[i];
                await ProcessLeaseAsync(lease, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Processes a single storage-event lease. Returns <see langword="true"/> if a job was matched and handled.</summary>
    public async Task<bool> ProcessLeaseAsync(
        IMessageLease lease,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);

        var payload = lease.Body.IsEmpty ? string.Empty : Encoding.UTF8.GetString(lease.Body.Span);
        if (!StorageEventParser.TryParseAny(
                payload,
                lease.Headers,
                _options.DefaultStoreName,
                _options.ContainerOrBucketStoreMappings,
                out var storageEvent,
                out var errorReason))
        {
            await lease.DeadLetterAsync("InvalidStorageEvent", errorReason, cancellationToken).ConfigureAwait(false);
            return false;
        }

        try
        {
            var status = await _handler.HandleAsync(storageEvent, cancellationToken).ConfigureAwait(false);
            switch (status)
            {
                case StorageEventHandlingStatus.QueueBusy:
                    await lease.AbandonAsync(
                            reason: "Local async upload queue is full.",
                            cancellationToken: cancellationToken)
                        .ConfigureAwait(false);
                    return false;

                case StorageEventHandlingStatus.Ignored:
                    await lease.CompleteAsync(cancellationToken).ConfigureAwait(false);
                    return false;

                default:
                    await lease.CompleteAsync(cancellationToken).ConfigureAwait(false);
                    return true;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var maxDeliveries = Math.Max(1, _options.MaxDeliveryCount);
            if (lease.DeliveryCount >= maxDeliveries)
            {
                await lease.DeadLetterAsync("StorageEventDispatchFailed", ex.Message, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            else
            {
                await lease.AbandonAsync(reason: ex.Message, cancellationToken: CancellationToken.None)
                    .ConfigureAwait(false);
            }

            return false;
        }
    }

    private IMessageSource ResolveSource()
    {
        if (sourceResolver is not null)
        {
            return sourceResolver.GetRequiredSource(_options.StorageEventSourceName);
        }

        if (directSource is not null)
        {
            return directSource;
        }

        throw new InvalidOperationException(
            "No Layer 0 IMessageSource or IMessageSourceResolver is registered for StorageEventDirectUploadConsumerWorker.");
    }
}
