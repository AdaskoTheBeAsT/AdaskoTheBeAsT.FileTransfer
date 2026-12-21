# ⚡ Async Scanning (Mode 2A / 2B), Direct-to-Cloud (Mode 3), Hybrid Routing & Domain Events

This recipe shows how to decouple HTTP upload lifetimes from malware scanning latency, persist job state across horizontally scaled pods with Dapper, inspect per-engine scan verdicts, connect to distributed `AdaskoTheBeAsT.FileScan.Worker` fleets over Layer 0 messaging or HMAC webhooks, enable direct-to-cloud presigned uploads, and wire React/Angular frontends.

---

## 📦 Packages

| Scenario | Packages |
| --- | --- |
| Mode 2A (in-process worker) & Hybrid routing | `AdaskoTheBeAsT.FileTransfer`, `AdaskoTheBeAsT.FileTransfer.DependencyInjection`, `AdaskoTheBeAsT.FileTransfer.AspNetCore` |
| Durable multi-pod `IUploadJobStore` (SQLite / SQL Server / PostgreSQL / MySQL / Oracle) | + `AdaskoTheBeAsT.FileTransfer.JobStore.Dapper` + your ADO.NET driver (`Microsoft.Data.Sqlite`, `Microsoft.Data.SqlClient`, `Npgsql`, `MySqlConnector`, or `Oracle.ManagedDataAccess.Core`) |
| Mode 2B (cloud queues, HMAC webhooks, Topology B/C quorum) | + `AdaskoTheBeAsT.FileTransfer.AsyncScan` + your Layer 0 `AdaskoTheBeAsT.Messaging.*` provider(s) |
| Mode 3 (presigned direct-to-cloud + storage events) | + `AdaskoTheBeAsT.FileTransfer.AsyncScan` + a Layer 0 `IPresignedUploadStorage` target (e.g., `AdaskoTheBeAsT.Storage.AwsS3`, `AzureBlob`, `GoogleCloud`) |

---

## 1️⃣ Mode 2A: Deferred Preliminary-Store Worker (`202 Accepted`)

Upload bytes are MIME-checked and persisted into a `quarantine` target during the HTTP request, then scanned and promoted asynchronously by `UploadProcessingWorker` (delegating each job to `IUploadJobProcessor`). Clean objects on copy-capable cloud stores promote with **zero egress** via `ServerSideCopyPromotionStrategy` (`IServerSideCopyStorage`).

```csharp
builder.Services.AddFileTransfer(ft => ft
    .AddAspNetCoreEndpoints()
    .AddAsyncUploadProcessing(o =>
    {
        o.QueueCapacity = 1024;
        o.MaxConcurrentWorkers = 4;
        o.QuarantineReaperInterval = TimeSpan.FromMinutes(5);
    })
    .AddStaging("shared", new UploadStagingOptions
    {
        Directory = "/var/uploads/staging",
        ComputeSha256 = true,
    })
    .AddBufferedFormSource("buffered")
    .AddStreamingMultipartSource("streaming")
    .AddPipeline("documents", p => p
        .UseStaging("shared")
        .AllowMimeTypes("application/pdf", "image/png", "image/jpeg")
        .UseLibmagicMimeDetector()
        .UseFileScanScanner(new FileScanUploadScannerOptions
        {
            Url = "https://filescan.internal",
            MaximumFileBytes = 100L * 1024 * 1024,
        }))
    .AddDirectoryTarget("quarantine", "/var/uploads/quarantine")
    .AddDirectoryTarget("final", "/var/uploads/final"));

var app = builder.Build();

// Optional live progress endpoints (install Notification.Sse and/or Notification.SignalR):
// app.MapSseUploadNotifications("/events/uploads", "upload").DisableRequestTimeout();
// app.MapSignalRUploadNotifications("/hubs/uploads").RequireAuthorization("upload").DisableRequestTimeout();

app.MapAsyncValidatedUpload("/uploads/async", o =>
{
    o.SourceName = "streaming";
    o.PipelineName = "documents";
    o.QuarantineTargetName = "quarantine";
    o.DestinationTargetName = "final";
    o.AuthorizationPolicy = "upload";
    o.QuarantineTimeToLive = TimeSpan.FromHours(24);
});

app.MapUploadStatus("/uploads/status/{jobId}", "upload");
app.MapUploadCancel("/uploads/{jobId}/cancel", "upload");
```

See `samples/UploadApi/Program.cs` for a complete runnable reference wiring `/uploads/async`, `/uploads/hybrid`, `/uploads/status/{jobId}`, and `/uploads/{jobId}/cancel` together with integration tests in `test/integ/UploadApi.IntegrationTest`.

---

## 2️⃣ Durable Multi-Pod Job Store (`JobStore.Dapper` — ADR 0020)

`AddAsyncUploadProcessing()` registers `InMemoryUploadJobStore` by default for single-instance hosts and tests. For multi-pod Kubernetes or HA deployments, replace it with `AdaskoTheBeAsT.FileTransfer.JobStore.Dapper`, which implements atomic row-version compare-and-swap (CAS) for `TryTransitionAsync` and `TryUpdateAsync` (including multi-engine quorum verdict accumulation) and replaces `IUploadJobStore` along with all segregated ISP slices (`IUploadJobReader`, `IUploadJobWriter`, `IUploadJobQueryStore`):

```csharp
using AdaskoTheBeAsT.FileTransfer.JobStore.Dapper;
using Npgsql;

builder.Services.AddFileTransfer(ft => ft
    .AddAspNetCoreEndpoints()
    .AddAsyncUploadProcessing());

// Replaces InMemoryUploadJobStore + IUploadJobReader / IUploadJobWriter / IUploadJobQueryStore:
builder.Services.AddDapperUploadJobStore(
    () => new NpgsqlConnection(builder.Configuration.GetConnectionString("UploadJobs")),
    PostgreSqlDapperUploadJobSqlDialect.Instance, // or SqlServer / Sqlite / MySql / Oracle DapperUploadJobSqlDialect.Instance
    options =>
    {
        options.SchemaName = "uploads";
        options.JobsTableName = "upload_jobs";
        options.QuarantineKeysTableName = "upload_job_quarantine_keys";
        options.MaxOptimisticConcurrencyRetries = 12;
    });

var app = builder.Build();

// Idempotent DDL bootstrap on startup (optional if managed by external migrations):
await app.Services
    .GetRequiredService<DapperUploadJobSchemaInitializer>()
    .EnsureSchemaAsync();
```

---

## 3️⃣ Hybrid Size-Threshold Routing (Mode 1 Sync ≤ 10 MiB / Mode 2 Async > 10 MiB)

Use `MapHybridValidatedUpload` to return `200 OK` (`X-Upload-Execution-Mode: Sync`) for small requests while automatically offloading large or chunked uploads to `202 Accepted` (`X-Upload-Execution-Mode: Async`):

```csharp
app.MapHybridValidatedUpload("/uploads/hybrid", o =>
{
    o.SourceName = "streaming";
    o.PipelineName = "documents";
    o.QuarantineTargetName = "quarantine";
    o.DestinationTargetName = "final";
    o.AuthorizationPolicy = "upload";
    o.HybridSyncThresholdBytes = 10L * 1024 * 1024; // 10 MiB
});
```

### Frontend Client, React & Angular Parity

TypeScript client (`@adaskothebeast/upload-client`):

```ts
import {
  cancelUpload,
  formatCancelUrl,
  isAsyncUploadAccepted,
  pollUploadStatus,
  uploadAsync,
  uploadStageFromJobStatus,
} from '@adaskothebeast/upload-client';

const response = await uploadAsync(options, 'multipart', files, onProgress, controller.signal, onFileProgress);
if (isAsyncUploadAccepted(response)) {
  const terminal = await pollUploadStatus(response.statusUrl, {
    accessToken: options.accessToken,
    intervalMs: 1000,
    signal: controller.signal,
    onStatus: status => console.log(uploadStageFromJobStatus(status.status), status.status),
  });
  console.log('Terminal async job:', terminal);
  // Or cancel an in-flight job:
  // await cancelUpload(formatCancelUrl(response.jobId, '/uploads/{jobId}/cancel'), options.accessToken);
} else {
  console.log('Sync upload completed immediately:', response.files);
}
```

React (`@adaskothebeast/react/upload`):

```tsx
import { AsyncUpload, HybridUpload } from '@adaskothebeast/react/upload';

<AsyncUpload
  url="/uploads/async"
  hubUrl="/hubs/uploads"
  cancelUrlTemplate="/uploads/{jobId}/cancel"
  accessToken={token}
  onAccepted={accepted => console.log('Queued job:', accepted.jobId)}
  onCompleted={result => console.log('Finished:', result)}
/>

<HybridUpload
  url="/uploads/hybrid"
  hubUrl="/hubs/uploads"
  cancelUrlTemplate="/uploads/{jobId}/cancel"
  accessToken={token}
  onCompleted={result => console.log('Sync or async result:', result)}
/>
```

Angular (`@adaskothebeast/angular/upload`):

```html
<!-- Import AsyncUpload and HybridUpload from '@adaskothebeast/angular/upload' -->
<adasko-async-upload
  [options]="{ url: '/uploads/async', hubUrl: '/hubs/uploads', cancelUrlTemplate: '/uploads/{jobId}/cancel', accessToken: token }"
  (accepted)="onAccepted($event)"
  (statusChanged)="onStatus($event)"
  (completed)="onCompleted($event)" />

<adasko-hybrid-upload
  [options]="{ url: '/uploads/hybrid', hubUrl: '/hubs/uploads', cancelUrlTemplate: '/uploads/{jobId}/cancel', accessToken: token }"
  (completed)="onCompleted($event)" />
```

---

## 4️⃣ Detailed Per-Engine Scan Diagnostics (`IDetailedUploadScanner` & `UploadScanResult`)

Scanners implementing `IDetailedUploadScanner` (including `CompositeUploadScanner`, `FileScanUploadScanner`, and `FileScanEngineUploadScanner`) return structured `UploadScanResult` metadata containing per-engine `UploadScanEngineOutcome` records (engine name, version, verdict, duration, and matched `UploadScanFinding` signatures/rules).

- On **clean** uploads, `ValidatedUpload.ScanResult` carries the full multi-engine audit trail without breaking existing `IUploadScanner` implementations.
- On **rejected** uploads (`UploadError.Malware` or `UploadError.ScanIncomplete`), `UploadRejectedException.ScanResult` exposes the structured verdict while `FormatSummary()` produces a concise safe diagnostic summary stored on `UploadJobFile.ScannerDetail`.

```csharp
try
{
    var batch = await pipeline.RunAsync(receiveAsync, storage, limits, cancellationToken: ct);
    foreach (var stored in batch.Files)
    {
        foreach (var engine in stored.File.ScanResult?.EffectiveEngines ?? [])
        {
            logger.LogInformation(
                "Engine {Engine} ({Version}) => {Verdict} in {DurationMs}ms",
                engine.EngineName,
                engine.EngineVersion,
                engine.Verdict,
                engine.Duration.TotalMilliseconds);
        }
    }
}
catch (UploadRejectedException ex) when (ex.ScanResult is not null)
{
    logger.LogWarning("Rejected ({Error}): {Summary}", ex.Error, ex.ScanResult.FormatSummary());
}
```

---

## 5️⃣ Mode 2B: Distributed `FileScan.Worker` over Layer 0 Messaging + HMAC Webhook

Dispatch claim-check `ScanJob` messages (with `VersionId` and length pinning) over any Layer 0 broker (`RabbitMQ`, `Kafka`, `Azure Service Bus`, `AWS SQS/SNS`, `GCP Pub/Sub`) and receive verdicts either via a broker consumer or an HMAC-verified HTTPS webhook:

```csharp
builder.Services.AddFileTransfer(ft => ft
    .AddAspNetCoreEndpoints()
    .AddAsyncUploadProcessing()
    .AddMessagingAsyncScanDispatcher(o =>
    {
        o.ScanJobPublisherName = "scan-jobs";
        o.ReplySinkName = "verdict-webhook";
    })
    .AddFileScanVerdictProcessor()
    // Option A: consume verdicts from a broker queue/topic:
    .AddFileScanVerdictConsumer(o => o.VerdictSourceName = "scan-verdicts")
    // Publish UploadDomainEvent notifications onto a Layer 0 event bus:
    .AddMessagingUploadEventPublisher(o =>
    {
        o.PublisherName = "domain-events";
        o.SubjectPrefix = "acme.uploads";
    }));

var app = builder.Build();

app.MapAsyncValidatedUpload("/uploads/cloud", o =>
{
    o.SourceName = "streaming";
    o.PipelineName = "documents";
    o.QuarantineTargetName = "s3-quarantine";
    o.DestinationTargetName = "s3-final";
    o.AuthorizationPolicy = "upload";
    o.Mode = UploadJobMode.CloudAsync;
    // Set ExpectedEngineCount = 2 for Topology B/C independent ClamAV + YARA-X worker fleets:
    o.ExpectedEngineCount = 2;
    o.PromotionMode = UploadPromotionMode.CopyAndDelete; // or TagInPlace
});

// Option B: receive HMAC-SHA256 signed verdicts over HTTPS webhook:
app.MapFileScanVerdictWebhook("/webhooks/filescan/verdict", o =>
{
    o.Secret = builder.Configuration["FileScan:WebhookSecret"]!;
    o.MaxClockSkew = TimeSpan.FromMinutes(5);
});
```

---

## 6️⃣ Mode 3: Direct-to-Cloud Presigned Uploads + Cloud Storage Event Trigger

Clients negotiate a short-lived presigned URL, upload directly to cloud quarantine without traversing the web API, and either cloud bucket notifications (`StorageEventDirectUploadConsumerWorker` delegating to `IStorageEventDirectUploadHandler` and Layer 0 `ICompositeStorageEventParser`) or `MapDirectUploadComplete` trigger scanning and promotion:

```csharp
builder.Services.AddFileTransfer(ft => ft
    .AddAspNetCoreEndpoints()
    .AddAsyncUploadProcessing()
    .AddMessagingAsyncScanDispatcher(o => o.ScanJobPublisherName = "scan-jobs")
    .AddFileScanVerdictProcessor()
    .AddStorageEventDirectUploadConsumer(o =>
    {
        o.StorageEventSourceName = "bucket-events";
        o.DefaultStoreName = "s3-quarantine";
    }));

var app = builder.Build();

app.MapDirectUploadNegotiation("/uploads/direct/negotiate", o =>
{
    o.PipelineName = "documents";
    o.QuarantineTargetName = "s3-quarantine";
    o.DestinationTargetName = "s3-final";
    o.AuthorizationPolicy = "upload";
    o.AllowedMimeTypes = ["application/pdf", "video/mp4"];
    o.MaxFileBytes = 500L * 1024 * 1024;
    o.PresignedUrlExpiry = TimeSpan.FromMinutes(10);
});

// Optional explicit completion fallback when bucket notifications are not wired:
app.MapDirectUploadComplete("/uploads/direct/{jobId}/complete", "upload");
```

---

## 🧩 SOLID Extension Points

All async, promotion, dispatch, verdict, and storage-event components follow SRP/OCP/ISP/DIP so hosts can replace or extend individual policies without modifying core pipelines:

| Extension Point | Responsibility & Default Implementations |
| --- | --- |
| `IUploadJobReader` / `IUploadJobWriter` / `IUploadJobQueryStore` | Segregated ISP slices composed by `IUploadJobStore` (`InMemoryUploadJobStore`, `DapperUploadJobStore`). |
| `IAsyncUploadQueueWriter` / `IAsyncUploadQueueReader` | Producer/consumer ISP slices composed by `IAsyncUploadQueue`. |
| `IUploadJobDispatcher` / `IUploadJobDispatcherSelector` | Priority-ordered OCP dispatch strategies (`ExternalAsyncScanDispatcherAdapter` priority 200, `LocalQueueUploadJobDispatcher` priority 100); register custom dispatchers for additional `UploadJobMode` flows. |
| `IUploadJobProcessor` | Executes single Mode 2A scan-and-promote lifecycle (`DefaultUploadJobProcessor`), keeping `UploadProcessingWorker` focused purely on hosting/concurrency/recovery. |
| `IUploadPromotionStrategy` | Pluggable OCP promotion strategies (`TagInPlacePromotionStrategy`, `ServerSideCopyPromotionStrategy`, plus streaming TOCTOU fallback) resolved via `IUploadPromotionService`. |
| `IStorageCapabilityProvider` / `StorageCapabilityResolver` | Capability discovery across storage decorators/adapters without concrete downcasts (`IServerSideCopyStorage`, `IObjectTagStorage`, `IPresignedUploadStorage`). |
| `IUploadProgressNotifier` / `IUploadProgressTransport` | DIP progress facade (`CompositeUploadProgressNotifier`) fanning out across any registered `IUploadProgressTransport` (`Notification.Sse`, `Notification.SignalR`, or custom transports; defaults to `NullUploadProgress.Instance` when none registered). |
| `IQuarantineCleanupService` / `IUploadJobEventNotifier` | Shared best-effort quarantine rollback and domain-event notification helpers reused across Mode 2A, Mode 2B, Mode 3, and the reaper. |
| `IVerdictEvaluator` / `IFileScanVerdictProcessor` | Pure multi-engine quorum and TOCTOU verdict evaluator (`DefaultVerdictEvaluator`) separated from broker/webhook I/O (`FileScanVerdictProcessor`). |
| `IStorageEventDirectUploadHandler` / `ICompositeStorageEventParser` | Pure Mode 3 event handler (`DefaultStorageEventDirectUploadHandler`) paired with Layer 0's DI-extensible `CompositeStorageEventParser` (register extra `IStorageEventParser` implementations to support custom cloud event envelopes). |

---

## 🛡️ Security Guardrails Built In

- **Strict IDOR protection:** `MapUploadStatus`, `MapUploadCancel`, and `MapDirectUploadComplete` verify `ClaimTypes.NameIdentifier == job.OwnerId` and return `404 Not Found` to foreign users.
- **TOCTOU version & size pinning:** `ExpectedVersion` (`ETag`/`VersionId`/`Generation`) and `ExpectedLength` are verified across scan and promotion; drift fails closed (`ScanIncomplete`) and deletes quarantined objects.
- **HMAC replay protection:** `MapFileScanVerdictWebhook` enforces bounded body reads (`413`), timestamp skew limits (`MaxClockSkew`), and constant-time SHA-256 verification via `WebhookHmacSigner`.
- **Automatic expiration reaping:** `QuarantineReaperHostedService` sweeps expired unfinished jobs and cleans up abandoned quarantine objects.

[⬅️ Back to Recipes](README.md) · [🏛️ ADRs 0015–0020](../adr/README.md)
