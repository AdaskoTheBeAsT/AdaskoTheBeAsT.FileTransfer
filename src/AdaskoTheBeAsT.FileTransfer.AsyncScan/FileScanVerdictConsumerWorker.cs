using System.Text.Json;
using AdaskoTheBeAsT.FileScan.Contracts;
using AdaskoTheBeAsT.Messaging.Abstractions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AdaskoTheBeAsT.FileTransfer.AsyncScan;

/// <summary>
/// Background worker that consumes <see cref="ScanJobResult"/> leases from a Layer 0 <see cref="IMessageSource"/>
/// and delegates each verdict to <see cref="FileScanVerdictProcessor"/> with dead-lettering for poison payloads.
/// </summary>
public sealed class FileScanVerdictConsumerWorker : BackgroundService
{
    private readonly IFileScanVerdictProcessor _processor;
    private readonly IMessageSourceResolver? _sourceResolver;
    private readonly IMessageSource? _directSource;
    private readonly FileScanVerdictConsumerOptions _options;
    private readonly ILogger<FileScanVerdictConsumerWorker> _logger;

    public FileScanVerdictConsumerWorker(
        IFileScanVerdictProcessor processor,
        IMessageSourceResolver? sourceResolver = null,
        IMessageSource? directSource = null,
        FileScanVerdictConsumerOptions? options = null,
        ILogger<FileScanVerdictConsumerWorker>? logger = null)
    {
        _processor = processor ?? throw new ArgumentNullException(nameof(processor));
        _sourceResolver = sourceResolver;
        _directSource = directSource;
        _options = options ?? new FileScanVerdictConsumerOptions();
        _logger = logger ?? NullLogger<FileScanVerdictConsumerWorker>.Instance;
    }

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
                _logger.LogWarning(
                    ex,
                    "Error receiving verdict messages from source '{SourceName}'.",
                    source.SourceName);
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

    /// <summary>Processes a single verdict lease. Exposed publicly for deterministic testing.</summary>
    public async Task<VerdictProcessingOutcome?> ProcessLeaseAsync(
        IMessageLease lease,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);

        ScanJobResult? verdict;
        try
        {
            verdict = JsonSerializer.Deserialize(lease.Body.Span, FileScanJsonSerializerContext.Default.ScanJobResult);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Dead-lettering invalid JSON verdict message {DeliveryId}.", lease.DeliveryId);
            await lease.DeadLetterAsync("InvalidVerdictJson", ex.Message, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (verdict is null)
        {
            await lease.DeadLetterAsync(
                    "EmptyVerdictPayload",
                    "Deserialized ScanJobResult was null.",
                    cancellationToken)
                .ConfigureAwait(false);
            return null;
        }

        try
        {
            var outcome = await _processor.ProcessVerdictAsync(verdict, cancellationToken).ConfigureAwait(false);
            await lease.CompleteAsync(cancellationToken).ConfigureAwait(false);
            return outcome;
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
                _logger.LogError(
                    ex,
                    "Dead-lettering verdict message {DeliveryId} after {DeliveryCount} deliveries.",
                    lease.DeliveryId,
                    lease.DeliveryCount);
                await lease.DeadLetterAsync("VerdictProcessingFailed", ex.Message, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            else
            {
                _logger.LogWarning(
                    ex,
                    "Abandoning verdict message {DeliveryId} (attempt {DeliveryCount}/{MaxDeliveryCount}).",
                    lease.DeliveryId,
                    lease.DeliveryCount,
                    maxDeliveries);
                await lease.AbandonAsync(reason: ex.Message, cancellationToken: CancellationToken.None)
                    .ConfigureAwait(false);
            }

            return null;
        }
    }

    private IMessageSource ResolveSource()
    {
        if (_sourceResolver is not null)
        {
            return _sourceResolver.GetRequiredSource(_options.VerdictSourceName);
        }

        if (_directSource is not null)
        {
            return _directSource;
        }

        throw new InvalidOperationException(
            "No Layer 0 IMessageSource or IMessageSourceResolver is registered for FileScanVerdictConsumerWorker.");
    }
}
