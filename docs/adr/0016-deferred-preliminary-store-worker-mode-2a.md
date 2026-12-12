# ADR 0016: Mode 2A Deferred Preliminary-Store Worker, Job Lifecycle, and Async Endpoints

- **Status:** Accepted
- **Date:** 2026-12-09
- **Context:** `AdaskoTheBeAsT.FileTransfer` Phase 3.2

## Context

Synchronous Mode 1 uploads (`MapValidatedUpload`) hold the HTTP request open until MIME validation, malware scanning, and final storage writes finish. For large uploads, slow scanners, or high-concurrency bursts, holding edge connections open across multi-minute scans degrades tail latency and exhausts gateway/proxy timeouts.

## Decision

1. **Extended `UploadStage` and Persistent Job Model (`IUploadJobStore`):**
   - Added `UploadStage.PendingScan` and `UploadStage.Promoting` to report asynchronous transitions cleanly over SignalR and client libraries.
   - Added `UploadJob`, `UploadJobFile`, `UploadJobStatus`, `UploadJobMode`, `UploadPromotionMode`, and `IUploadJobStore` with atomic compare-and-swap transitions (`TryTransitionAsync`, `TryUpdateAsync`) and an in-memory default (`InMemoryUploadJobStore`).
   - Added `UploadPipeline.StageToQuarantineAsync(...)` to validate size, SHA-256, and MIME types and durably stage into a preliminary quarantine target without running the synchronous malware scan.
2. **In-Process Mode 2A Worker (`UploadProcessingWorker`) & Quarantine Reaper (`QuarantineReaperHostedService`):**
   - Bounded `Channel<Guid>` (`IAsyncUploadQueue`) applies backpressure (`503 Busy` when saturated) and rolls back quarantined blobs if enqueuing fails.
   - Startup recovery re-enqueues unfinished `PendingScan` jobs so restarts do not strand uploads.
   - `UploadProcessingWorker` scans quarantined objects with TOCTOU `IfMatch` version pinning, promotes clean batches through `IUploadPromotionService` (zero-egress `IServerSideCopyStorage`, `IObjectTagStorage` tag-in-place, or streaming fallback), cleans up quarantined blobs on completion/rejection/cancellation, and broadcasts SignalR + `IUploadEventPublisher` updates.
   - `QuarantineReaperHostedService` sweeps expired unfinished jobs and deletes abandoned quarantine objects.
3. **Minimal API Endpoints & Frontend Client:**
   - `MapAsyncValidatedUpload` returns `202 Accepted` with `Location` header pointing to `MapUploadStatus`.
   - `MapUploadStatus` and `MapUploadCancel` enforce strict `ClaimTypes.NameIdentifier == job.OwnerId` IDOR checks (`404 Not Found` for foreign owners) and cancel in-flight worker tokens via `IUploadJobCancellationRegistry`.
   - `frontend/libs/client` supports `'PendingScan'` and `'Promoting'` stages plus `uploadAsync`, `getUploadStatus`, and `cancelUpload`.

## Consequences

- Callers decouple HTTP request lifetimes from malware scanning latency without deploying external message brokers yet.
- The exact same `UploadJob` model, `IUploadJobStore`, `IUploadPromotionService`, `MapUploadStatus`, `MapUploadCancel`, and SignalR stages scale seamlessly to Mode 2B external brokers (ADR 0017) and Mode 3 direct-to-cloud uploads (ADR 0018).
## Post-Refactor Addendum (2026-12-12)

Following the SOLID architecture review, Dapper durability implementation, and full-stack parity work:

- **Interface Segregation (ISP):** `IUploadJobStore` is now composed from `IUploadJobReader`, `IUploadJobWriter`, and `IUploadJobQueryStore`; `IAsyncUploadQueue` is split into `IAsyncUploadQueueWriter` and `IAsyncUploadQueueReader`.
- **Single Responsibility & Open/Closed (SRP/OCP):**
  - `UploadProcessingWorker` focuses strictly on bounded concurrency and startup recovery, delegating per-job scanning/promotion to `IUploadJobProcessor` (`DefaultUploadJobProcessor`).
  - Mode dispatch uses priority-ordered `IUploadJobDispatcher` strategies (`LocalQueueUploadJobDispatcher`, `ExternalAsyncScanDispatcherAdapter`) selected by `IUploadJobDispatcherSelector`.
  - Promotion strategies are pluggable via `IUploadPromotionStrategy` (`TagInPlacePromotionStrategy`, `ServerSideCopyPromotionStrategy`, plus streaming TOCTOU fallback), resolving storage capabilities through `IStorageCapabilityProvider` / `StorageCapabilityResolver` without concrete adapter downcasts.
  - Shared best-effort quarantine rollback (`IQuarantineCleanupService`) and domain-event emission (`IUploadJobEventNotifier`) eliminate duplication across workers, endpoints, and the reaper.
- **Dependency Inversion (DIP):** Executors (`IHttpUploadExecutor`, `AsyncUploadExecutor`, `DirectUploadExecutor`, `ITusUploadExecutor`) depend on `IUploadProgressNotifier` instead of concrete `SignalRUploadProgress`.
- **Durable Multi-Pod Persistence:** Production multi-pod deployments replace `InMemoryUploadJobStore` with `AdaskoTheBeAsT.FileTransfer.JobStore.Dapper` (see [ADR 0020](0020-durable-upload-job-store-dapper.md)).
- **Detailed Scan Diagnostics & Frontend Parity:** Scanners implementing `IDetailedUploadScanner` populate `UploadScanResult` (per-engine outcomes, versions, timings, and matched rules) on `ValidatedUpload` and `UploadRejectedException`. `samples/UploadApi`, `@adaskothebeast/upload-react` (`AsyncUpload`, `HybridUpload`), and `@adaskothebeast/upload-angular` (`adasko-async-upload`, `adasko-hybrid-upload`) provide full Mode 2A/Hybrid parity including `pollUploadStatus` and live job cancellation.
