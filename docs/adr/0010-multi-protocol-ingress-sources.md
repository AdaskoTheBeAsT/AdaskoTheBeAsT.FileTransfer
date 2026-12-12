# 0010: Multi-protocol ingress sources (Buffered, Streaming + Manifest, Tus 1.0.0, gRPC, HotChocolate)

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

Modern platforms ingest files through wildly different protocols: classic browser `<form>` posts, large streaming HTTP multipart uploads, flaky mobile/VPN connections requiring pause-and-resume, high-throughput HTTP/2 microservice-to-microservice streams, and GraphQL APIs. Re-implementing staging, MIME inspection, malware scanning, and rollback per protocol inevitably introduces security drift and inconsistent limits.

## Decision

Keep every ingress protocol as a thin adapter that feeds the exact same `UploadPipeline` (private staging -> MIME -> scan -> atomic commit):

1. **Buffered Form (`BufferedFormUploadSource` in `AspNetCore`)**: Convenient `IFormFile` ingestion with conservative defaults (`32 MiB` / file, `64 MiB` / batch).
2. **Streaming Multipart (`Source.Multipart`)**: `MultipartReader` streaming up to `2 GiB` without buffering into ASP.NET Core form memory, plus an optional verified file-size manifest (`X-Upload-Manifest: 1` + leading `__uploadFileSizes` JSON array) for exact file-byte reception progress. Any mismatch between declared and actual bytes rejects the request before inspection.
3. **Native Tus 1.0.0 (`Source.Tus`)**: Zero-external-dependency implementation of Tus 1.0.0 (`creation`, `creation-with-upload`, `termination`, `expiration`, `checksum` with `sha256`) backed by owner-isolated, restart-recoverable `DiskTusUploadStore` with byte/session budgets. Completed uploads finalize directly through `UploadPipeline`.
4. **gRPC Streaming (`Source.Grpc`)**: Turnkey `adaskothebeast.filetransfer.v1.FileTransferUpload` service (`Upload`, `UploadWithProgress` bidirectional progress, `Download` server streaming with 64 KiB chunks) plus bring-your-own-proto `IGrpcUploadExecutor` and `IGrpcDownloadExecutor`. Maps domain errors to standard gRPC status codes and `upload-error` / `download-error` trailers.
5. **HotChocolate 16 GraphQL (`Source.HotChocolate`)**: Integrates the GraphQL Multipart Request `Upload` scalar (`IFile`) via `IHotChocolateUploadExecutor` and `HotChocolateUploadErrorFilter`, translating `UploadRejectedException` into sanitized `FILE_TRANSFER_*` error extension codes.

## Alternatives Considered

1. **Depend on third-party Tus server packages**: External Tus libraries own their own middleware lifecycle, storage abstractions, and auth hooks, making strict pre-commit staging + owner isolation + zero-dependency alignment harder. Building native Tus 1.0.0 keeps full control over checksum verification, session budgets, and pipeline finalization.
2. **Require every gRPC caller to adopt our `.proto`**: Blocks teams with existing service schemas. Providing both turnkey proto and `IGrpcUploadExecutor`/`IGrpcDownloadExecutor` serves both audiences.

## Consequences

- ✅ Identical security guarantees (staging, MIME, malware, limits, rollback) regardless of ingress transport.
- ✅ Consistent error taxonomy across HTTP status codes, gRPC status codes/trailers, and GraphQL error extensions.
- ⚠️ Every source adapter must keep request overhead bounded (`MaxRequestBytes = MaxBatchBytes + 1 MiB`) and avoid exposing internal exception text to callers.
