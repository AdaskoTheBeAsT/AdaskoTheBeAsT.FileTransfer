# 0009: Composite multi-storage write policies, per-store + avg progress & failover downloads

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

Enterprise workloads often require writing the same validated file to multiple backends simultaneously (e.g., cross-cloud DR across Azure Blob + S3, or parallel artifact distribution to Artifactory + NuGet), reporting both individual backend progress and a single aggregated percentage to the user, handling partial failures cleanly according to business durability requirements, and supporting either upload-only fan-out or automatic failover on download.

## Decision

1. **`CompositeUploadStorage`**:
   - Accepts named `UploadStorageTarget(Name, Storage, IsPrimary)` entries (at most one primary; defaults to index 0 when unspecified).
   - Executes writes in `UploadExecutionMode.Sequential` or `UploadExecutionMode.Parallel` (reusing zero-copy `ConcurrentStreamViews`).
   - Supports three explicit write policies (`UploadStorageWritePolicy`):
     - `AllMustSucceed` *(default)*: Every target must confirm; any failure triggers compensating `DeleteAsync` on confirmed targets (bounded by `RollbackTimeout`, default 15 s).
     - `PrimaryRequired`: Succeeds if the primary target confirms; secondary failures are recorded in `StorageReceipt.Targets` (`Succeeded = false`) and surfaced via `OnTargetFailure`.
     - `Quorum`: Succeeds when at least `MinimumSucceededTargets` (default strict majority `(N / 2) + 1`) confirm; otherwise rolls back confirmed targets.
   - Preserves every backend's native identifier and version in `StorageReceipt.Targets` (`IReadOnlyList<StorageTargetReceipt>`) alongside `GetTargetReceipt(string)`.
   - `DeleteAsync` rolls back every confirmed member target using its own recorded native receipt.
2. **Dual progress reporting (per-store + monotonic aggregated average)**:
   - Internal `CompositeProgressAggregator` tracks cumulative bytes per target, emits a monotonically non-decreasing aggregated average (`sum(targetBytes) / targetCount`) to standard `IProgress<long>`, and emits per-target + aggregated-average `StorageTargetProgressUpdate` events to `IStorageTargetProgress` -> `UploadPipeline` -> `IUploadStorageProgress` -> SignalR `UploadStorageTargetProgress`.
3. **`CompositeDownloadStorage` & configurable DI modes (`CompositeStorageMode`)**:
   - Attempts named `DownloadStorageTarget` entries in priority order.
   - Resolves each target's native ID and optional `If-Match` version from `DownloadRequest.Targets`, automatically skipping targets marked `Succeeded = false` during upload.
   - Fails over on configurable `FailoverErrors` (default `DownloadError.Unavailable`, `DownloadError.NotFound`) and optionally unexpected exceptions (`FailoverOnUnexpectedException = true`), invoking `OnFailover`.
   - DI builders explicitly separate **upload-only** (`AddCompositeUploadTarget` / `.UseUploadOnly()`) from **upload + failover download** (`AddCompositeTarget` / `.EnableFailoverDownload()` / `AddCompositeDownloadTarget`), and allow mixing upload-only members via `.AddUploadOnlyTarget(...)`.

## Alternatives Considered

1. **Background async replication after returning HTTP `200 OK`**: Loses synchronous durability guarantees and hides storage failures from the uploading client. Rejected for core `CompositeUploadStorage` (apps that want async eventual replication can still write to one target and replicate asynchronously).
2. **Report only sum of bytes or only slowest target**: Sum of bytes confuses clients expecting `0..fileLength`, while slowest target hides progress when one fast target finishes and another stalls. Aggregated average + per-store progress gives accurate UX for both single-bar and multi-bar UIs.

## Consequences

- ✅ Supports both strict multi-cloud durability (`AllMustSucceed` / `Quorum`) and best-effort mirroring (`PrimaryRequired`).
- ✅ Cross-provider failover works even when backends assign completely different ID formats (e.g., Artifactory path vs NuGet `id/version`).
- ✅ Upload-only vs upload+failover download is explicitly enforced at DI registration and startup validation time.
