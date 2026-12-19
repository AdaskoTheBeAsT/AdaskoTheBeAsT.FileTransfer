# 0011: Real-time progress contracts, SignalR events & user-scoped authorization

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

Uploading large files through staging, MIME verification, multi-engine malware scanning, and multi-target storage can take seconds to minutes. Users need live visibility into *where* their upload is without exposing one user's upload progress to another user or coupling the core pipeline to SignalR.

## Decision

1. **Layered transport-agnostic progress interfaces in core**:
   - `IUploadProgress`: Batch-level stage progress (`Receiving`, `CheckingMime`, `Scanning`, `Storing`, `Completed`, `Rejected`, `Failed`, `Canceled`) with integer `Percentage` calculated via `Int128` overflow-safe math.
   - `IUploadFileProgress : IUploadProgress`: Per-file stage start/progress/completion (`UploadFileProgress`).
   - `IUploadStorageProgress : IUploadProgress`: Per-storage-target + aggregated-average updates (`UploadStorageTargetProgress`) emitted by `CompositeUploadStorage` through `IStorageTargetProgress`.
2. **Authenticated, user-scoped SignalR delivery (`UploadProgressHub`)**:
   - Clients correlate events via a caller-supplied UUID in `X-Upload-Id`.
   - `SignalRUploadProgress` delivers messages exclusively to `Clients.User(nameIdentifier)` using `ClaimTypes.NameIdentifier` so users can never eavesdrop on another user's operation ID.
   - Emits `UploadProgressDetailed` (6 args including whole percentage), preserves `UploadProgress` (5 args) for backwards compatibility, and emits `UploadStorageTargetProgress` for multi-storage visibility.
3. **Best-effort, non-replayed semantics**:
   - Progress updates never fail or block an upload and are not persisted for replay. The HTTP/gRPC response remains the sole authoritative result.
   - JWT `access_token` query-string parsing is documented to be scoped strictly to the SignalR hub path over HTTPS.

## Alternatives Considered

1. **Unauthenticated SignalR group keyed only by `X-Upload-Id`**: Allows any client that guesses or leaks an upload ID to subscribe to another user's events. Rejected in favor of `Clients.User(NameIdentifier)`.
2. **Store progress in a database and poll via HTTP**: Adds database write amplification and latency. Rejected; SignalR (or gRPC bidi stream) gives push semantics with zero DB load.

## Consequences

- ✅ Core pipeline remains completely independent of SignalR and ASP.NET Core.
- ✅ Strong tenant/user isolation for live progress streams.
- ✅ Supports single-store and multi-store UX seamlessly.
- ⚠️ Multi-instance deployments require a SignalR backplane (Redis or Azure SignalR Service) when hub connections and upload HTTP requests hit different nodes.

## v2.0.0 Update (ADR 0021)

As of v2.0.0 ([ADR 0021](0021-pluggable-notification-transports-signalr-and-sse.md)):
- SignalR moved out of `AdaskoTheBeAsT.FileTransfer.AspNetCore` into **`AdaskoTheBeAsT.FileTransfer.Notification.SignalR`** (`AddSignalRUploadNotifications` / `MapSignalRUploadNotifications`), joined by **`AdaskoTheBeAsT.FileTransfer.Notification.Sse`** (`AddSseUploadNotifications` / `MapSseUploadNotifications`) with equivalent user-scoped IDOR protection, connection caps (`429`), bounded channels, heartbeats, and auth-expiration cancellation.
- Producers depend on `IUploadProgressNotifier` (`CompositeUploadProgressNotifier`), fanning out to any registered `IUploadProgressTransport` implementations (0, 1, or N).
- The legacy 6-arg `UploadProgressDetailed` and 5-arg `UploadProgress` positional RPCs were replaced by a single canonical JSON object payload (`UploadProgressEvent`) under event name `UploadProgress`, matching `UploadFileProgressEvent` (`UploadFileProgress`) and `UploadStorageTargetProgressEvent` (`UploadStorageTargetProgress`) identically across both SignalR and SSE.
