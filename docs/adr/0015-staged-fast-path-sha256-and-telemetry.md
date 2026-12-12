# ADR 0015: Staged Zero-Copy Scan Fast Path, Incremental SHA-256, and OpenTelemetry Instrumentation

- **Status:** Accepted
- **Date:** 2026-12-09
- **Context:** `AdaskoTheBeAsT.FileTransfer` Phase 3.1

## Context

In the Mode 1 synchronous upload pipeline (`UploadPipeline.RunAsync`), every uploaded file is already staged once to a private, bounded temporary workspace on disk (`UploadStaging`) before MIME inspection, malware scanning, and final storage. Previously:
1. Every `IUploadScanner` had to stream the staged file bytes back over TCP or HTTP (`zINSTREAM` / `POST /scan`), even when a co-located ClamAV or `FileScan.WebApi` sidecar mounted the staging volume read-only (`:ro`).
2. Callers who needed content-addressing, deduplication, or audit digests had to re-read the staged file a second time to compute SHA-256.
3. No built-in `ActivitySource` or `Meter` existed for OpenTelemetry tracing and metrics across upload duration, bytes, scan verdicts, promotion modes, or quarantine cleanup.

## Decision

1. **Opt-In `IStagedUploadScanner` Interface:**
   - Added `StagedScanFile(Key, FullPath, RelativePath, Length, Sha256Hex)` and `IStagedUploadScanner : IUploadScanner`.
   - `UploadPipeline` automatically invokes `ScanStagedFileAsync` when a scanner implements `IStagedUploadScanner`, falling back seamlessly to `ScanAsync(Stream, long, CancellationToken)` for stream-only scanners.
   - `CompositeUploadScanner` implements `IStagedUploadScanner`, allowing zero-copy sidecar scanners and network-streaming scanners to compose together sequentially or in parallel.
2. **Scanner Fast Paths (consolidated in [ADR 0019](0019-consolidate-malware-scanners-on-filescan.md)):**
   - `FileScanEngineUploadScanner` implements `IStagedUploadScanner` over Layer 2 `IScanEngine`, dispatching `ScanStagedFileAsync` to `IScanEngine.ScanLocalFileAsync` (enabling zero-copy ClamAV `:ro` mount `zSCAN`/`zCONTSCAN`, native YARA-X mmap, and `CompositeScanEngine` shared file handles).
   - `FileScanUploadScanner` implements `IStagedUploadScanner`, routing to `ScanReferenceAsync` against `FileScanUploadScannerOptions.StagedStoreName` when configured.
3. **Single-Pass Incremental SHA-256 in `UploadStaging`:**
   - `UploadStagingOptions.ComputeSha256` (default `true`) hashes bytes incrementally inside `StagingWriter` during initial ingress with zero extra disk I/O, populating `ValidatedUpload.Sha256`.
4. **Zero-Dependency BCL Telemetry (`FileTransferTelemetry`):**
   - Added `ActivitySource("AdaskoTheBeAsT.FileTransfer")` and `Meter("AdaskoTheBeAsT.FileTransfer")` recording upload starts/completions/bytes/duration, scan verdicts/durations/modes, promotion strategies, and reaped quarantine jobs.

## Consequences

- Sidecar deployments eliminate double network serialization for large files while keeping strict `:ro` mount confinement and fail-closed length verification.
- Existing `IUploadScanner` implementations and `ValidatedUpload` callers remain 100% source- and behavior-compatible.
