# 0004: Split `IUploadStorage` / `IDownloadStorage`, zero-buffer streaming & mandatory IDOR guard

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

Early upload libraries often combine upload and download onto a single `IFileStorage` interface and buffer downloaded blobs into memory or temporary disk files before writing the HTTP response. Combining both directions prevents least-privilege architectures (write-only partner dropboxes, read-only geo-replicated CDN origins) and exposes apps to IDOR (Insecure Direct Object Reference) vulnerabilities if route parameters map straight to storage keys.

## Decision

1. **Split storage contracts and independent DI registries**:
   - `IUploadStorage` handles create-only staged writes (`StoreAsync`) and rollback (`DeleteAsync`).
   - `IDownloadStorage` handles live streaming reads (`OpenReadAsync` returning an `IAsyncDisposable` `DownloadResult`) plus helper extension `DownloadToAsync`.
   - Every `Storage.*` package provides `Add*UploadTarget`, `Add*DownloadTarget`, and convenience `Add*Target` (which registers both under the same name).
2. **Zero-buffering streaming downloads**:
   - Every `IDownloadStorage` streams bytes straight from the backend SDK/socket/HTTP response (or a backpressure-bounded `System.IO.Pipelines.Pipe` for push-style SDKs like Google Cloud Storage) directly to the HTTP or gRPC response stream.
   - `DownloadResult` owns underlying transport resources (`HttpResponseMessage`, SSH/FTP/SMB sessions, `FileStream`) and guarantees deterministic cleanup via `await using`.
3. **Mandatory `ResolveFileAsync` IDOR defense & hardened HTTP headers**:
   - `MapFileDownload` requires an app-supplied `ResolveFileAsync(HttpContext, string routeId, CancellationToken)` delegate returning `DownloadResolution.Allow(...)`, `NotFound()`, or `Forbid()`. Raw storage keys are never accepted directly from URLs.
   - Responses emit `X-Content-Type-Options: nosniff`, `Content-Disposition: attachment` (header-sanitized + RFC 5987 `filename*`), `Cache-Control: private, no-store`, and full RFC 9110 `Range` (`206`/`416`), `ETag` / `If-None-Match` (`304`), `If-Match` (`412`), `If-Range`, and `HEAD` semantics.

## Alternatives Considered

1. **Single `IStorage` interface**: Cannot enforce write-only ingest vs read-only replica separation in DI or credentials. Rejected.
2. **Direct URL-to-storage-key mapping**: Trivial to misconfigure into IDOR and path-traversal bugs. Rejected.

## Consequences

- ✅ Constant memory footprint even for multi-gigabyte downloads.
- ✅ Supports asymmetric read/write topologies (e.g. ingest bucket vs read replica, or upload-only dropboxes).
- ✅ Eliminates whole classes of IDOR, XSS-via-inline-SVG/HTML, header-injection, and proxy-caching vulnerabilities by default.
- ⚠️ Callers using `IDownloadStorage.OpenReadAsync` directly must always dispose `DownloadResult` with `await using`.
