using AdaskoTheBeAsT.FileScan.Contracts;
using AdaskoTheBeAsT.Messaging.Webhook;

namespace AdaskoTheBeAsT.FileTransfer.AsyncScan;

/// <summary>Configures <see cref="MessagingAsyncScanDispatcher"/> for publishing Mode 2B/3 claim-check scan jobs.</summary>
public sealed class MessagingAsyncScanDispatcherOptions
{
    /// <summary>Optional named Layer 0 <c>IMessagePublisher</c> resolved via <c>IMessagePublisherResolver</c>. Null uses the default publisher.</summary>
    public string? ScanJobPublisherName { get; set; }

    /// <summary>Optional <see cref="ScanJob.ReplySinkName"/> instructing <c>FileScan.Worker</c> where to send verdicts.</summary>
    public string? ReplySinkName { get; set; }

    /// <summary>
    /// Optional mapping from FileTransfer <see cref="UploadJob.QuarantineTargetName"/> to the Layer 0 store name
    /// configured on <c>FileScan.Worker</c>. When omitted, <see cref="UploadJob.QuarantineTargetName"/> is used verbatim.
    /// </summary>
    public IDictionary<string, string>? QuarantineStoreNameMap { get; set; }

    /// <summary>Optional callback to customize <see cref="ScanEngineOptions"/> per file before publishing.</summary>
    public Func<UploadJob, UploadJobFile, ScanEngineOptions?>? ConfigureEngineOptions { get; set; }
}

/// <summary>Configures <see cref="FileScanVerdictWebhookEndpoints.MapFileScanVerdictWebhook(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder, string, FileScanVerdictWebhookOptions)"/>.</summary>
public sealed class FileScanVerdictWebhookOptions
{
    /// <summary>HMAC-SHA256 shared secret matching the outbound <c>WebhookPublisherOptions.SigningSecret</c>.</summary>
    public string Secret { get; set; } = string.Empty;

    /// <summary>HTTP header containing the Unix-seconds UTC timestamp. Defaults to <c>X-Messaging-Timestamp</c>.</summary>
    public string TimestampHeaderName { get; set; } = WebhookHmacSigner.DefaultTimestampHeaderName;

    /// <summary>HTTP header containing the <c>sha256=&lt;hex&gt;</c> HMAC signature. Defaults to <c>X-Messaging-Signature-256</c>.</summary>
    public string SignatureHeaderName { get; set; } = WebhookHmacSigner.DefaultSignatureHeaderName;

    /// <summary>Maximum allowed absolute clock skew between the request timestamp and current UTC time. Defaults to 5 minutes.</summary>
    public TimeSpan MaxClockSkew { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Maximum accepted webhook body size in bytes to prevent DoS allocations. Defaults to 1 MiB.</summary>
    public long MaxBodyBytes { get; set; } = 1024L * 1024;

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Secret);
        ArgumentException.ThrowIfNullOrWhiteSpace(TimestampHeaderName);
        ArgumentException.ThrowIfNullOrWhiteSpace(SignatureHeaderName);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(MaxClockSkew, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxBodyBytes);
    }
}

/// <summary>Configures <see cref="FileScanVerdictConsumerWorker"/> consuming broker verdict leases.</summary>
public sealed class FileScanVerdictConsumerOptions
{
    /// <summary>Optional named Layer 0 <c>IMessageSource</c> resolved via <c>IMessageSourceResolver</c>.</summary>
    public string? VerdictSourceName { get; set; }

    public int MaxBatchSize { get; set; } = 10;

    public TimeSpan MaxWaitTime { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Maximum delivery attempts before dead-lettering a failing verdict lease. Defaults to 5.</summary>
    public int MaxDeliveryCount { get; set; } = 5;

    public TimeSpan ErrorBackoff { get; set; } = TimeSpan.FromSeconds(2);
}

/// <summary>Configures <see cref="StorageEventDirectUploadConsumerWorker"/> consuming cloud storage object-creation events for Mode 3.</summary>
public sealed class StorageEventDirectUploadConsumerOptions
{
    /// <summary>Optional named Layer 0 <c>IMessageSource</c> carrying cloud storage notifications.</summary>
    public string? StorageEventSourceName { get; set; }

    /// <summary>Optional fallback Layer 0 store name when no bucket/container mapping matches.</summary>
    public string? DefaultStoreName { get; set; }

    /// <summary>Optional case-insensitive mapping from cloud container/bucket name to named store identifier.</summary>
    public IReadOnlyDictionary<string, string>? ContainerOrBucketStoreMappings { get; set; }

    public int MaxBatchSize { get; set; } = 10;

    public TimeSpan MaxWaitTime { get; set; } = TimeSpan.FromSeconds(5);

    public int MaxDeliveryCount { get; set; } = 5;

    public TimeSpan ErrorBackoff { get; set; } = TimeSpan.FromSeconds(2);
}

/// <summary>Configures <see cref="MessagingUploadEventPublisher"/> emitting <see cref="UploadDomainEvent"/> messages over Layer 0 messaging.</summary>
public sealed class MessagingUploadEventPublisherOptions
{
    /// <summary>Optional named Layer 0 <c>IMessagePublisher</c> resolved via <c>IMessagePublisherResolver</c>.</summary>
    public string? PublisherName { get; set; }

    /// <summary>Message subject prefix (combined with lower-cased <see cref="UploadEventType"/>). Defaults to <c>filetransfer.upload</c>.</summary>
    public string SubjectPrefix { get; set; } = "filetransfer.upload";
}
