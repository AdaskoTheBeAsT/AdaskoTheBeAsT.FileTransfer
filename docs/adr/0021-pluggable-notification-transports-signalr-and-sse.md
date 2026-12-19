# 0021: Pluggable notification transports (`Notification.SignalR` & `Notification.Sse`)

- **Status:** Accepted
- **Date:** 2026-12-17
- **Updates:** [ADR 0002](0002-modular-package-topology.md), [ADR 0011](0011-realtime-progress-and-signalr-security.md), [ADR 0016](0016-deferred-preliminary-store-worker-mode-2a.md)

## Context

In v1.0.0, `AdaskoTheBeAsT.FileTransfer.AspNetCore` hard-wired SignalR inside `AddUploadEndpoints()`, shipped `UploadProgressHub` and `MapUploadProgress(...)`, emitted two redundant RPC shapes per progress tick (`UploadProgressDetailed` with 6 positional arguments + legacy `UploadProgress` with 5 positional arguments), and coupled `@adaskothebeast/upload-client` directly to `@microsoft/signalr`.

Many teams want one of four notification postures without hidden transitive dependencies or forced WebSocket negotiation:

1. **No push transport** (Mode 2A/2B/3 polling via `GET /uploads/status/{jobId}`, or gRPC bidirectional streaming).
2. **Server-Sent Events (SSE) only** using native .NET 10/11 `TypedResults.ServerSentEvents` and zero-dependency browser `EventSource` / `fetch()` streaming.
3. **SignalR only** for WebSockets/long-polling and Redis/Azure SignalR backplanes.
4. **SignalR + SSE simultaneously** (or custom transports such as WebPush or webhooks) with identical wire event schemas.

## Decision

1. **Introduce the `Notification.*` package family (v2.0.0 breaking change):**
   - Strip SignalR completely from `AdaskoTheBeAsT.FileTransfer.AspNetCore` (no `AddSignalR()`, no `UploadProgressHub`, no `SignalRUploadProgress`, no `MapUploadProgress`).
   - Ship **`AdaskoTheBeAsT.FileTransfer.Notification.SignalR`** (`UploadProgressHub`, `SignalRUploadProgressTransport`, `AddSignalRUploadNotifications`, `MapSignalRUploadNotifications`).
   - Ship **`AdaskoTheBeAsT.FileTransfer.Notification.Sse`** (`SseUploadNotificationOptions`, `InMemoryUploadProgressStreamBroker`, `SseUploadProgressTransport`, `AddSseUploadNotifications`, `MapSseUploadNotifications`).
   - Neither transport package depends on `AdaskoTheBeAsT.FileTransfer.AspNetCore`; both reference only `AdaskoTheBeAsT.FileTransfer`, `AdaskoTheBeAsT.FileTransfer.DependencyInjection`, and `<FrameworkReference Include="Microsoft.AspNetCore.App" />`.

2. **Keep transport-agnostic contracts and composite fan-out in core `AdaskoTheBeAsT.FileTransfer` (Option A):**
   - Separate the application facade (`IUploadProgressNotifier`, always bound to `CompositeUploadProgressNotifier`) from pluggable transport plugins (`IUploadProgressTransport`, registered via `TryAddEnumerable` through `AddUploadProgressTransport<T>()`).
   - `CompositeUploadProgressNotifier` uses 0/1/N fast paths: zero transports returns `NullUploadProgress.Instance`, one transport returns its reporter directly without wrapper allocation, and 2+ transports fan out concurrently with per-transport exception isolation while implementing both `IUploadFileProgress` and `IUploadStorageProgress` (LSP).
   - Define segregated push-stream broker slices (`IUploadProgressStreamPublisher` and `IUploadProgressStreamSubscriber`) and `UploadProgressStreamMessage` in core `AdaskoTheBeAsT.FileTransfer` so non-web workers and future distributed backplanes (e.g., Redis/Messaging) can publish without referencing `Microsoft.AspNetCore.App`.

3. **Unify wire event names & single-object JSON DTOs across all transports:**
   - Replace v1.x's dual positional SignalR RPCs (`UploadProgressDetailed` + 5-arg `UploadProgress`) with three canonical single-object JSON DTOs using `UploadNotificationEventNames`:
     - `UploadProgress` -> `UploadProgressEvent`
     - `UploadFileProgress` -> `UploadFileProgressEvent`
     - `UploadStorageTargetProgress` -> `UploadStorageTargetProgressEvent`
     - `Heartbeat` -> `UploadNotificationHeartbeatEvent` (SSE keepalive)

4. **Enforce ADR 0011 security & operational parity on SSE:**
   - Require `.RequireAuthorization(authorizationPolicy).RequireAuthorization()` and verify `ClaimTypes.NameIdentifier` (`403 Forbidden` if missing).
   - Key subscriptions strictly by authenticated `userId`; treat optional `?operationId={guid}` strictly as an in-user filter (`400 Bad Request` if invalid or `Guid.Empty`) so foreign users can never observe another user's events.
   - Bound per-connection channels (`BoundedChannelFullMode.DropOldest`), enforce `MaxConnectionsPerUser` and `MaxTotalConnections` (`429 Too Many Requests`), emit an immediate + periodic `Heartbeat` frame, set `X-Accel-Buffering: no`, and link cancellation to `RequestAborted`, `ApplicationStopping`, `MaxConnectionDuration`, and the auth ticket's `ExpiresUtc`.

5. **Decouple frontend `@adaskothebeast/upload-client` from SignalR:**
   - Replace `UploadOptions.hubUrl: string` with optional `progress?: UploadProgressTransport`.
   - Ship zero-dependency `createSseProgressTransport(sseUrl, accessToken?)` in the main entry point (cookie-authenticated `EventSource` when `accessToken` is omitted; `fetch()` SSE streaming with `Authorization: Bearer` header when `accessToken` is supplied so JWTs never enter URL query strings).
   - Move `createSignalRProgressTransport(hubUrl, accessToken?)` to subpath export `@adaskothebeast/upload-client/signalr` with `@microsoft/signalr` as an optional peer dependency.

## Alternatives Considered

1. **Separate `AdaskoTheBeAsT.FileTransfer.Notification.Abstractions` micro-package:** Rejected to stay consistent with `Detector.*`, `Scanner.*`, `Source.*`, and `JobStore.*` (none ship per-category `*.Abstractions` packages; all shared progress interfaces already live in zero-ASP.NET-Core `AdaskoTheBeAsT.FileTransfer`).
2. **Keep SignalR inside `AspNetCore` and add SSE alongside it:** Rejected because polling-only and SSE-only apps would still carry hidden SignalR service registrations and hub metadata, violating ISP/Common Reuse Principle.
3. **Pass JWT tokens in `?access_token=` on browser `EventSource` for SSE:** Rejected because query strings leak into proxy/access logs and browser history; `fetch()` streaming with `Authorization: Bearer` keeps Bearer tokens in request headers.

## Consequences

- ✅ Zero hidden SignalR or SSE registrations in `AdaskoTheBeAsT.FileTransfer.AspNetCore`.
- ✅ Identical JSON wire contracts across SSE, SignalR, and custom `IUploadProgressTransport` implementations.
- ✅ Concurrent multi-transport fan-out with per-transport fault isolation and zero wrapper overhead for 0 or 1 transport.
- ✅ Frontend apps using SSE or polling-only uploads drop the `@microsoft/signalr` bundle completely.
- ⚠️ Major version breaking change (`2.0.0`): apps migrating from v1.x must add `Notification.SignalR` and/or `Notification.Sse`, switch `MapUploadProgress` to `MapSignalRUploadNotifications` / `MapSseUploadNotifications`, and update clients from `UploadProgressDetailed` to the single-object `UploadProgress` JSON payload.
