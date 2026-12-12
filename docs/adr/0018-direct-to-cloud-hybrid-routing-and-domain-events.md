# ADR 0018: Mode 3 Direct-to-Cloud Presigned Uploads, Hybrid Threshold Routing & Domain Events

- **Status:** Accepted
- **Date:** 2026-12-09
- **Context:** `AdaskoTheBeAsT.FileTransfer` Phase 3.4

## Context

For very large uploads (hundreds of megabytes to multi-gigabyte media/artifacts), proxying every byte through the ASP.NET Core web tier adds unnecessary bandwidth cost and memory/connection pressure when clients can upload directly to cloud quarantine storage via short-lived presigned URLs. Conversely, small uploads (avatars, receipts, small PDFs) still benefit from instant synchronous `200 OK` responses without forcing clients to poll. Finally, downstream domain services (search indexers, thumbnails, notifications, audit logs) need reliable lifecycle notifications whenever uploads are accepted, scanned, promoted, rejected, failed, canceled, or expired.

## Decision

1. **Mode 3 Direct-to-Cloud Presigned Negotiation & Completion:**
   - `MapDirectUploadNegotiation` validates caller identity, filename, `MaxFileBytes` (`413`), and optional `AllowedMimeTypes` (`415`), generates an opaque server-owned `objectKey`, calls Layer 0 `IPresignedUploadStorage.CreatePresignedUploadAsync(...)` with short expiry and max-bytes constraint, persists a `DirectToCloud` `UploadJob`, and returns `201 Created` (`DirectUploadNegotiateResponse`).
   - Two trigger mechanisms initiate scanning after the client finishes uploading to quarantine:
     - **Cloud Event Trigger (`StorageEventDirectUploadConsumerWorker`):** Consumes broker notifications (Azure Event Grid, AWS S3 / EventBridge / SNS, GCS Pub/Sub) through Layer 0 `StorageEventParser.TryParseAny(...)`, looks up the job via `IUploadJobStore.FindByQuarantineObjectKeyAsync`, rejects objects exceeding the negotiated size (`TooLarge`), pins the provider-reported `VersionId`, and dispatches scanning to `IAsyncScanDispatcher` (Mode 2B) or `IAsyncUploadQueue` (Mode 2A).
     - **Explicit Completion Trigger (`MapDirectUploadComplete`):** Authenticated fallback endpoint enforcing owner IDOR checks, pinning optional version/length metadata, and dispatching scanning when cloud bucket events are not provisioned.
2. **Hybrid Size-Threshold Routing (`MapHybridValidatedUpload`):**
   - Inspects `HttpRequest.ContentLength` against `AsyncUploadEndpointOptions.HybridSyncThresholdBytes` (default `10 MiB`).
   - Requests with a known `Content-Length <= HybridSyncThresholdBytes` run synchronously via Mode 1 (`200 OK`, header `X-Upload-Execution-Mode: Sync`).
   - Larger or chunked/unknown-length requests automatically spill into Mode 2A/2B (`202 Accepted`, header `X-Upload-Execution-Mode: Async`) using the exact same URL and client contract (`uploadAsync` + `isAsyncUploadAccepted` in `@adaskothebeast/upload-client`).
3. **Structured Upload Domain Events (`IUploadEventPublisher` & `MessagingUploadEventPublisher`):**
   - Core defines `UploadEventType` (`UploadAccepted`, `ScanCompleted`, `UploadPromoted`, `UploadRejected`, `UploadFailed`, `UploadCanceled`, `QuarantineExpired`), `UploadDomainEvent`, `IUploadEventPublisher`, and `NullUploadEventPublisher`.
   - `AdaskoTheBeAsT.FileTransfer.AsyncScan` provides `MessagingUploadEventPublisher` (with AOT-friendly source-generated `UploadDomainEventJsonContext`) publishing domain events onto any Layer 0 `IMessagePublisher` with W3C trace context and correlation headers.

## Consequences

- Applications can adopt one unified upload architecture that smoothly scales from Mode 1 sync (small files) through Mode 2A in-process workers and Mode 2B cloud scan fleets up to Mode 3 zero-proxy direct-to-cloud uploads.
- Cloud-native storage events are normalized by Layer 0 `StorageEventParser`, eliminating vendor-specific JSON parsing from application code.
## Post-Refactor Addendum (2026-12-12)

- **Separated Mode 3 Event Handling (SRP/DIP):** `StorageEventDirectUploadConsumerWorker` delegates cloud storage notification processing to `IStorageEventDirectUploadHandler` (`DefaultStorageEventDirectUploadHandler`) so size-pinning, object-key correlation, and Mode 2A/2B dispatch can be unit-tested independently of broker polling.
- **Extensible Layer 0 Storage Event Parsing (OCP):** Layer 0 `AdaskoTheBeAsT.Storage.Abstractions` now exposes `ICompositeStorageEventParser` (`CompositeStorageEventParser`, registered in `AddStorageCore()`) and `StorageEventParser.DefaultParsers` / `StorageEventParser.TryParseAny(IEnumerable<IStorageEventParser>, ...)`, allowing applications to register custom `IStorageEventParser` implementations in DI without modifying the static parser list.
- **Hybrid & Direct Frontend/Sample Parity:** `samples/UploadApi` exposes `/uploads/hybrid` (`MapHybridValidatedUpload`), and both `@adaskothebeast/upload-react` (`HybridUpload`) and `@adaskothebeast/upload-angular` (`adasko-hybrid-upload`) seamlessly handle both immediate `200 OK` sync responses and `202 Accepted` polling/cancellation lifecycles.
