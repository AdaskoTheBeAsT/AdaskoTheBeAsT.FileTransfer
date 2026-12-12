using System.Diagnostics;
using System.Globalization;
using AdaskoTheBeAsT.FileScan.Contracts;
using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.Messaging.Abstractions;

namespace AdaskoTheBeAsT.FileTransfer.AsyncScan;

/// <summary>
/// Mode 2B/3 <see cref="IAsyncScanDispatcher"/> that publishes claim-check <see cref="ScanJob"/> envelopes
/// over Layer 0 <see cref="IMessagePublisher"/> (RabbitMQ, Kafka, Azure Service Bus, AWS SQS/SNS, GCP Pub/Sub, etc.)
/// with W3C trace propagation and TOCTOU version/length pinning.
/// </summary>
public sealed class MessagingAsyncScanDispatcher : IAsyncScanDispatcher
{
    private readonly IMessagePublisherResolver? _publisherResolver;
    private readonly IMessagePublisher? _directPublisher;
    private readonly IUploadJobWriter _jobWriter;
    private readonly TimeProvider _timeProvider;
    private readonly MessagingAsyncScanDispatcherOptions _options;

    public MessagingAsyncScanDispatcher(
        IUploadJobWriter jobWriter,
        IMessagePublisherResolver? publisherResolver = null,
        IMessagePublisher? directPublisher = null,
        TimeProvider? timeProvider = null,
        MessagingAsyncScanDispatcherOptions? options = null)
    {
        _jobWriter = jobWriter ?? throw new ArgumentNullException(nameof(jobWriter));
        _publisherResolver = publisherResolver;
        _directPublisher = directPublisher;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _options = options ?? new MessagingAsyncScanDispatcherOptions();
    }

    public async Task DispatchAsync(
        UploadJob job,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        var publisher = ResolvePublisher();
        var storeName = ResolveStoreName(job.QuarantineTargetName);
        var activity = Activity.Current;

        for (var i = 0; i < job.Files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = job.Files[i];
            var correlationId = string.Create(CultureInfo.InvariantCulture, $"{job.JobId:D}:{i}");

            var scanJob = new ScanJob
            {
                JobId = job.JobId.ToString("D"),
                CorrelationId = correlationId,
                StoreName = storeName,
                ObjectKey = item.QuarantineReceipt.Id,
                ExpectedVersion = item.QuarantineReceipt.Version,
                ExpectedLength = item.File.Length,
                Options = _options.ConfigureEngineOptions?.Invoke(job, item),
                ReplySinkName = _options.ReplySinkName,
            };

            var headers = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["filetransfer-job-id"] = job.JobId.ToString("D"),
                ["filetransfer-pipeline"] = job.PipelineName,
                ["filetransfer-quarantine-target"] = job.QuarantineTargetName,
                ["filetransfer-file-index"] = i.ToString(CultureInfo.InvariantCulture),
            };
            if (!string.IsNullOrWhiteSpace(item.File.Sha256))
            {
                headers["filetransfer-sha256"] = item.File.Sha256;
            }

            var message = OutboundMessage.FromJson(
                scanJob,
                FileScanJsonSerializerContext.Default.ScanJob,
                messageId: $"{job.JobId:N}-{i}",
                correlationId: correlationId,
                subject: "filescan.job",
                partitionKey: job.JobId.ToString("D"),
                traceParent: activity?.Id,
                traceState: activity?.TraceStateString,
                headers: headers);

            await publisher.PublishAsync(message, cancellationToken).ConfigureAwait(false);
        }

        // Best-effort transition from PendingScan to Scanning; race-safe if a fast verdict already transitioned it.
        await _jobWriter.TryTransitionAsync(
            job.JobId,
            UploadJobStatus.PendingScan,
            job with
            {
                Status = UploadJobStatus.Scanning,
                UpdatedAtUtc = _timeProvider.GetUtcNow(),
            },
            cancellationToken).ConfigureAwait(false);
    }

    private IMessagePublisher ResolvePublisher()
    {
        if (_publisherResolver is not null)
        {
            return _publisherResolver.GetRequiredPublisher(_options.ScanJobPublisherName);
        }

        if (_directPublisher is not null)
        {
            return _directPublisher;
        }

        throw new InvalidOperationException(
            "No Layer 0 IMessagePublisher or IMessagePublisherResolver is registered for MessagingAsyncScanDispatcher.");
    }

    private string ResolveStoreName(string quarantineTargetName)
    {
        if (_options.QuarantineStoreNameMap is not null
            && _options.QuarantineStoreNameMap.TryGetValue(quarantineTargetName, out var mapped)
            && !string.IsNullOrWhiteSpace(mapped))
        {
            return mapped;
        }

        return quarantineTargetName;
    }
}
