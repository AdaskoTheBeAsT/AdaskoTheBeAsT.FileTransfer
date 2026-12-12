using System.Diagnostics;
using System.Text.Json.Serialization;
using AdaskoTheBeAsT.Messaging.Abstractions;

namespace AdaskoTheBeAsT.FileTransfer.AsyncScan;

/// <summary>
/// Source-generated System.Text.Json context for serializing <see cref="UploadDomainEvent"/> payloads
/// cleanly across Layer 0 messaging brokers without reflection.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(UploadDomainEvent))]
public sealed partial class UploadDomainEventJsonContext : JsonSerializerContext;

/// <summary>
/// Publishes FileTransfer <see cref="UploadDomainEvent"/> lifecycle notifications over any Layer 0
/// <see cref="IMessagePublisher"/> (Service Bus, EventBridge, SNS, SQS, RabbitMQ, Kafka, Pub/Sub, Webhook).
/// </summary>
public sealed class MessagingUploadEventPublisher : IUploadEventPublisher
{
    private readonly IMessagePublisherResolver? _publisherResolver;
    private readonly IMessagePublisher? _directPublisher;
    private readonly MessagingUploadEventPublisherOptions _options;

    public MessagingUploadEventPublisher(
        IMessagePublisherResolver? publisherResolver = null,
        IMessagePublisher? directPublisher = null,
        MessagingUploadEventPublisherOptions? options = null)
    {
        _publisherResolver = publisherResolver;
        _directPublisher = directPublisher;
        _options = options ?? new MessagingUploadEventPublisherOptions();
    }

    public async ValueTask PublishAsync(
        UploadDomainEvent domainEvent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        var publisher = ResolvePublisher();
        var activity = Activity.Current;
        var prefix = string.IsNullOrWhiteSpace(_options.SubjectPrefix)
            ? "filetransfer.upload"
            : _options.SubjectPrefix.TrimEnd('.');
        var subject = $"{prefix}.{domainEvent.EventType.ToString().ToLowerInvariant()}";

        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["upload-event-type"] = domainEvent.EventType.ToString(),
            ["upload-job-id"] = domainEvent.JobId.ToString("D"),
            ["upload-pipeline"] = domainEvent.PipelineName,
            ["upload-target"] = domainEvent.TargetName,
        };

        var message = OutboundMessage.FromJson(
            domainEvent,
            UploadDomainEventJsonContext.Default.UploadDomainEvent,
            messageId: domainEvent.EventId.ToString("D"),
            correlationId: domainEvent.JobId.ToString("D"),
            subject: subject,
            partitionKey: domainEvent.JobId.ToString("D"),
            traceParent: activity?.Id,
            traceState: activity?.TraceStateString,
            headers: headers);

        await publisher.PublishAsync(message, cancellationToken).ConfigureAwait(false);
    }

    private IMessagePublisher ResolvePublisher()
    {
        if (_publisherResolver is not null)
        {
            return _publisherResolver.GetRequiredPublisher(_options.PublisherName);
        }

        if (_directPublisher is not null)
        {
            return _directPublisher;
        }

        throw new InvalidOperationException(
            "No Layer 0 IMessagePublisher or IMessagePublisherResolver is registered for MessagingUploadEventPublisher.");
    }
}
