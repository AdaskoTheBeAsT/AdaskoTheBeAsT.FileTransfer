# ADR 0017: Mode 2B Cloud Async Scan/Verdict Pipeline, Quorum Aggregation & Zero-Egress Promotion

- **Status:** Accepted
- **Date:** 2026-12-09
- **Context:** `AdaskoTheBeAsT.FileTransfer` Phase 3.3 (`AdaskoTheBeAsT.FileTransfer.AsyncScan`)

## Context

In distributed or multi-cloud deployments, malware scanning runs out-of-process inside horizontally scaled `AdaskoTheBeAsT.FileScan.Worker` fleets (backed by ClamAV, YARA-X, or both) isolated from the web API tier. `FileTransfer` must dispatch claim-check scan jobs over Layer 0 `AdaskoTheBeAsT.Messaging` brokers without streaming file bytes through the message bus, safely reconcile asynchronous verdicts (whether from a single composite worker or from independent per-engine workers), protect against TOCTOU object replacement, and promote verified clean blobs without unnecessary cloud egress.

## Decision

1. **Dedicated Optional Package (`AdaskoTheBeAsT.FileTransfer.AsyncScan`):**
   - Keeps Layer 0 `AdaskoTheBeAsT.Messaging.*` and Layer 2 `AdaskoTheBeAsT.FileScan.Contracts` out of the core `AdaskoTheBeAsT.FileTransfer` and `AdaskoTheBeAsT.FileTransfer.AspNetCore` packages.
   - Wires dual local-project / NuGet references (`UseLocalMessagingProjects`, `UseLocalFileScanProjects`, `UseLocalStorageProjects`) via root `Directory.Build.props` and `Directory.Packages.props`.
2. **Claim-Check Job Dispatch (`MessagingAsyncScanDispatcher`):**
   - Implements `IAsyncScanDispatcher` by publishing `FileScan.Contracts.ScanJob` messages over Layer 0 `IMessagePublisher` (`IMessagePublisherResolver` or direct `IMessagePublisher`).
   - Pins `StoreName`, `ObjectKey`, `ExpectedVersion` (`QuarantineReceipt.Version`), and `ExpectedLength` (`ValidatedUpload.Length`), propagates W3C `traceparent`/`tracestate` and `filetransfer-sha256` headers, and transitions the job `PendingScan -> Scanning`.
3. **Verdict Reconciliation & Multi-Engine Quorum (`FileScanVerdictProcessor`):**
   - Reconciles `ScanJobResult` payloads using optimistic CAS (`IUploadJobStore.TryUpdateAsync`) so duplicate deliveries or simultaneous verdicts never trigger double promotion.
   - Enforces fail-closed TOCTOU checks: mismatches on `ScannedVersion` or `ScannedBytes` reject the job (`ScanIncomplete`) and delete quarantined objects.
   - Supports both **Topology A** (`ExpectedEngineCount = 1`, single composite worker) and **Topology B/C** (`ExpectedEngineCount > 1`, independent per-engine worker fleets): any non-clean engine verdict (`Infected`, `Incomplete`, `Unavailable`) short-circuits immediately, whereas promotion only executes once every file achieves `Clean` across `ExpectedEngineCount` distinct engines.
4. **Dual Verdict Delivery Channels (Webhook & Broker Consumer):**
   - **`MapFileScanVerdictWebhook`:** Minimal API endpoint enforcing `MaxBodyBytes` (`413`), replay-window timestamp checks (`MaxClockSkew`, `401`), and constant-time HMAC-SHA256 verification via `WebhookHmacSigner` (`X-Messaging-Timestamp` + `X-Messaging-Signature-256`).
   - **`FileScanVerdictConsumerWorker`:** `BackgroundService` consuming `IMessageLease` batches from Layer 0 `IMessageSource`, dead-lettering malformed JSON or exhausted retries (`MaxDeliveryCount`) and abandoning transient failures.
5. **Zero-Egress Promotion & Expiration Reaping:**
   - Clean batches promote via `IUploadPromotionService` (`IServerSideCopyStorage.CopyAsync` with `expectedSourceVersion`, `IObjectTagStorage.SetTagsAsync` in-place tagging, or TOCTOU `IfMatch` streaming fallback with partial-batch rollback).
   - `QuarantineReaperHostedService` periodically marks abandoned non-terminal jobs `Expired` and removes orphaned quarantine blobs.

## Consequences

- FileTransfer connects seamlessly to `AdaskoTheBeAsT.FileScan.Worker` over RabbitMQ, Kafka, Azure Service Bus, Azure Event Hubs, Azure Storage Queue, AWS SQS/SNS/EventBridge, GCP Pub/Sub, or HTTPS HMAC webhooks without duplicating any broker or scanner code.
- Promotion avoids downloading and re-uploading multi-gigabyte clean blobs whenever the quarantine and destination live on a copy-capable or tag-capable Layer 0 storage provider.
## Post-Refactor Addendum (2026-12-12)

- **Testable Pure Verdict Evaluation (SRP/DIP):** `FileScanVerdictProcessor` now implements `IFileScanVerdictProcessor` and delegates pure TOCTOU validation and multi-engine quorum calculation to `IVerdictEvaluator` (`DefaultVerdictEvaluator`), while webhook and broker endpoints depend on `IFileScanVerdictProcessor` rather than the concrete class.
- **Pluggable Dispatch & Promotion (OCP):** External `IAsyncScanDispatcher` registrations participate through `ExternalAsyncScanDispatcherAdapter` (`IUploadJobDispatcher`, priority 200), and zero-egress promotion uses pluggable `IUploadPromotionStrategy` implementations (`TagInPlacePromotionStrategy`, `ServerSideCopyPromotionStrategy`) discovering Layer 0 capabilities via `IStorageCapabilityProvider` / `StorageCapabilityResolver`.
- **Multi-Pod Quorum CAS Durability:** Multi-pod webhook and broker verdict ingestion is backed by atomic row-version CAS in `AdaskoTheBeAsT.FileTransfer.JobStore.Dapper` (see [ADR 0020](0020-durable-upload-job-store-dapper.md)), verified under concurrent 6-engine quorum updates on SQLite WAL.
