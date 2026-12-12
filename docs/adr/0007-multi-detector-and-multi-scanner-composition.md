# 0007: Multi-detector & multi-scanner composition with zero-copy `ConcurrentStreamViews`

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

High-security environments frequently require defense-in-depth: combining multiple MIME detectors (e.g., `Libmagic` + `FileSignatures`) and multiple malware engines (e.g., `ClamAV` signature AV + `YARA-X` custom threat rules). Running multiple engines sequentially doubles latency on large files, while running them naively in parallel on a single `Stream` corrupts the shared stream position or forces duplicating multi-hundred-megabyte files into memory.

## Decision

1. **Zero-copy `ConcurrentStreamViews`**:
   - For `FileStream` (the normal private staging case), creates independent `RandomAccessReadOnlyStream` views over the same `SafeFileHandle` using `RandomAccess.ReadAsync`, enabling true lock-free parallel reads with zero extra RAM or disk copies.
   - For `MemoryStream` with exposed buffer, creates independent read-only `MemoryStream` slices.
   - For arbitrary seekable streams, falls back to `SynchronizedSeekableReadOnlyStream` with a shared `SemaphoreSlim` gate.
   - For non-seekable streams passed directly to `CompositeUploadMimeDetector`, buffers only a bounded inspection prefix (`DefaultNonSeekableInspectionBytes = 64 KiB`, max `1 MiB`).
2. **`CompositeUploadMimeDetector` strategies (`UploadMimeDetectionStrategy`)**:
   - `Unanimous` *(default)*: Every detector must detect a MIME type and agree (case-insensitive).
   - `Consensus`: At least one detector detects a MIME type, and all non-null detectors agree (`null` abstains — essential when mixing `Libmagic` with `FileSignatures` for `text/plain`).
   - `FirstDetected`: First non-null result in registration order.
   - Supports both `UploadExecutionMode.Sequential` and `UploadExecutionMode.Parallel`.
3. **`CompositeUploadScanner` fail-closed semantics**:
   - Every configured scanner must return `ScanVerdict.Clean`.
   - `MaximumFileBytes` is automatically `min(scanner.MaximumFileBytes)` across all scanners.
   - **Infection-preserving cancellation**: By default (`CancelOnFirstNonClean = false`), parallel scans immediately cancel peer scanners on `ScanVerdict.Infected`, but allow peers to finish when one returns `Incomplete` or `Unavailable` so a true `Infected` verdict is never masked by a transient outage.

## Alternatives Considered

1. **Copy staged file N times on disk or in RAM for parallel readers**: Wastes disk I/O, staging budget, and memory for files up to 2 GiB. Rejected.
2. **Majority voting for malware scanners**: Unsafe — if one engine flags malware and another does not have that signature yet, the file MUST be rejected. Rejected in favor of unanimous-clean.

## Consequences

- ✅ Parallel multi-detector, multi-scanner, and multi-storage fan-out run concurrently over 2 GiB staged files with virtually zero extra memory.
- ✅ Security posture strictly tightens as more engines are added (fail-closed `min` size limit, unanimous clean, never masks infections).
- ⚠️ Parallel scanning increases concurrent network/CPU demand on external scanner services; size scanner pools accordingly.
