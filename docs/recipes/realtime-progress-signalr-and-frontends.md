# 📡 Recipe: Real-Time Progress with SSE, SignalR, Angular & React

> **TL;DR:** Stream live upload stages (`Receiving`, `CheckingMime`, `PendingScan`, `Scanning`, `Promoting`, `Storing`, `Completed` / `Rejected`), **per-file and per-store + aggregated-average multi-storage progress** over **Server-Sent Events (`Notification.Sse`)**, **SignalR (`Notification.SignalR`)**, or **both simultaneously** — with identical JSON payloads and drop-in Angular & React components!

## 🎯 When to use this recipe

- ✅ You want live upload progress bars showing network upload %, MIME/malware inspection steps, async scan stages, and backend storage transfer %.
- ✅ You want zero-dependency native Server-Sent Events (`TypedResults.ServerSentEvents`) without pulling SignalR into your server or frontend bundle.
- ✅ You use SignalR (or run SSE + SignalR together) with identical single-object JSON event payloads.
- ✅ You use `CompositeUploadStorage` and want to display **individual progress per storage target** alongside the **overall average**.

## 📦 Choose Your Notification Package(s) (v2.0.0)

`AdaskoTheBeAsT.FileTransfer.AspNetCore` does **not** ship or register SignalR or SSE implicitly. Pick any combination:

```powershell
# Option 1: Server-Sent Events only (zero SignalR server/client dependencies)
dotnet add package AdaskoTheBeAsT.FileTransfer.Notification.Sse --version 2.0.0

# Option 2: SignalR only (WebSockets / long-polling / Redis or Azure SignalR backplanes)
dotnet add package AdaskoTheBeAsT.FileTransfer.Notification.SignalR --version 2.0.0

# Option 3: Install both for simultaneous fan-out (or neither for polling-only / gRPC streaming)
```

Register and map whichever transport(s) you installed:

```csharp
using AdaskoTheBeAsT.FileTransfer.Notification.SignalR;
using AdaskoTheBeAsT.FileTransfer.Notification.Sse;

builder.Services.AddFileTransfer(ft => ft
    .AddAspNetCoreEndpoints()
    .AddSseUploadNotifications()      // Registers SseUploadProgressTransport + InMemoryUploadProgressStreamBroker
    .AddSignalRUploadNotifications()  // Registers SignalR + SignalRUploadProgressTransport
    /* ... staging, sources, pipelines, targets ... */);

app.MapSseUploadNotifications("/events/uploads", "write-uploads")
    .DisableRequestTimeout();

app.MapSignalRUploadNotifications("/hubs/uploads")
    .DisableRequestTimeout();
```

## 🔄 Unified Wire Events (Identical on SSE & SignalR)

Connect using the **same authenticated user (`ClaimTypes.NameIdentifier`)** as the HTTP upload request, and correlate events by the UUID sent in `X-Upload-Id` (and optionally `?operationId={guid}` on `/events/uploads`):

| Event Name | Single JSON Object Payload | When to use |
| --- | --- | --- |
| **`UploadProgress`** | `{ operationId, stage, fileNumber, bytes, totalBytes, percentage }` | Batch-level stage & percentage progress bar (`percentage` is whole `0..100` or `null`) |
| **`UploadFileProgress`** | `{ operationId, fileNumber, stage, status, bytes, totalBytes, percentage }` | Per-file stage start, transfer progress, and completion (`InProgress` / `Completed`) |
| **`UploadStorageTargetProgress`** | `{ operationId, fileNumber, targetName, status, bytes, totalBytes, percentage, aggregatedAverageBytes, aggregatedAveragePercentage, error }` | Multi-storage fan-out: live **per-store progress + aggregated average** across all targets |
| **`Heartbeat`** *(SSE only)* | `{ timestampUtc }` | Immediate + periodic keepalive frames preventing proxy idle timeouts |

## 🧑‍💻 JavaScript / TypeScript Client (`@adaskothebeast/upload-client`)

### Zero-dependency SSE (default)

```ts
import { createSseProgressTransport, upload } from "@adaskothebeast/upload-client";

// Cookie authentication uses native EventSource({ withCredentials: true }).
// Supplying accessToken switches to fetch() SSE streaming with Authorization: Bearer ...
// so JWT tokens never enter URL query strings.
const progress = createSseProgressTransport("/events/uploads", getAccessToken);

const result = await upload(
  { endpoint: "/uploads/stream", progress, accessToken: getAccessToken },
  "multipart",
  files,
  stage => console.log("Batch:", stage),
  abortController.signal,
  file => console.log("File:", file),
  target => console.log("Storage target:", target),
);
```

### Opt-in SignalR (`@adaskothebeast/upload-client/signalr`)

Install `@microsoft/signalr` only if you use the SignalR subpath:

```ts
import { upload } from "@adaskothebeast/upload-client";
import { createSignalRProgressTransport } from "@adaskothebeast/upload-client/signalr";

const progress = createSignalRProgressTransport("/hubs/uploads", getAccessToken);

const result = await upload(
  { endpoint: "/uploads/stream", progress, accessToken: getAccessToken },
  "multipart",
  files,
  stage => console.log("Batch:", stage),
  abortController.signal,
  file => console.log("File:", file),
  target => console.log("Storage target:", target),
);
```

### No push transport (HTTP / polling only)

Omit `progress` completely when using synchronous uploads without live UI bars or Mode 2A/2B/3 polling via `pollUploadStatus(...)`:

```ts
import { upload } from "@adaskothebeast/upload-client";

const result = await upload(
  { endpoint: "/uploads/stream", accessToken: getAccessToken },
  "multipart",
  files,
  () => {},
  abortController.signal,
);
```

## 🔐 Security & Operational Guardrails

- **User-scoped IDOR defense:** Both SignalR (`Clients.User(userId)`) and SSE (`InMemoryUploadProgressStreamBroker` keyed strictly by `ClaimTypes.NameIdentifier`) ensure User B can never observe User A's events even when supplying User A's `operationId`.
- **Auth expiration:** `MapSignalRUploadNotifications` sets `CloseOnAuthenticationExpiration = true`. `MapSseUploadNotifications` enforces `MaxConnectionDuration` (default `1h`) and cancels the SSE stream when the authenticated ticket's `ExpiresUtc` elapses.
- **SSE connection caps & backpressure:** `SseUploadNotificationOptions` enforces `MaxConnectionsPerUser` (default `8`), `MaxTotalConnections` (default `4096`, returning `429 Too Many Requests`), and bounded `DropOldest` per-connection channels (`ChannelCapacity = 128`).
- **Reverse proxies & HTTP/2:** Apply `.DisableRequestTimeout()` on both `/events/uploads` and `/hubs/uploads`. `MapSseUploadNotifications` sets `X-Accel-Buffering: no` and sends periodic `Heartbeat` frames. Prefer **HTTP/2 or HTTP/3** for SSE so browsers are not constrained by HTTP/1.1's ~6 concurrent connections per origin.
- **JWT tokens:** For SSE with Bearer auth, `createSseProgressTransport` sends `Authorization: Bearer <token>` over `fetch()` streaming (never in query strings). For SignalR browser WebSockets, restrict `?access_token=` parsing strictly to `/hubs/uploads` over HTTPS and exclude query strings from access logs:

```csharp
options.Events = new JwtBearerEvents
{
    OnMessageReceived = context =>
    {
        var token = context.Request.Query["access_token"];
        if (!string.IsNullOrEmpty(token)
            && context.HttpContext.Request.Path.StartsWithSegments("/hubs/uploads"))
        {
            context.Token = token;
        }
        return Task.CompletedTask;
    },
};
```

## 🎨 Running the Angular, React & Vue Nx Demos

This repository ships three standalone Nx 24.1 + Yarn 4.19.0 workspaces under `frontend/angular`, `frontend/react`, and `frontend/vue`. Each workspace provides a publishable library (`@adaskothebeast/file-transfer-angular`, `@adaskothebeast/file-transfer-react`, or `@adaskothebeast/file-transfer-vue`) containing the upload client, SSE/SignalR transports, live snapshot adapter, upload controls (`BufferedUpload`, `MultipartUpload`, `AsyncUpload`, `HybridUpload`), and 8 visual layouts, plus 8 standalone `ui-*` apps (`ui-list`, `ui-matrix`, `ui-cards`, `ui-board`, `ui-split`, `ui-inbox`, `ui-swipe`, `ui-activity`) with a live **SSE / SignalR / None** transport toggle:

1. Start the sample API + ClamAV + YARA-X stack:
   ```powershell
   docker compose up --build
   ```
2. Start any layout app in Angular (`4200`–`4207`), React (`4210`–`4217`), or Vue (`4220`–`4227`) with Node.js 24.15+:
   ```powershell
   cd frontend/angular   # or frontend/react or frontend/vue
   yarn install
   yarn start:list       # or start:matrix, start:cards, start:board, start:split, start:inbox, start:swipe, start:activity
   ```

In your own app, import `BufferedUpload`, `MultipartUpload`, `AsyncUpload`, `HybridUpload`, or `FileTransferWorkbench` from `@adaskothebeast/file-transfer-angular`, `@adaskothebeast/file-transfer-react`, or `@adaskothebeast/file-transfer-vue` (plus the package's `styles.css`) and pass `endpoint`, optional `progress` (`createSseProgressTransport` or `createSignalRProgressTransport`), and optional `accessToken`.

## ⚠️ Notes for Production Scale-Out

- Live events over SSE and SignalR are **best-effort and never replayed** — always rely on the HTTP response status/body (`200 OK` / `202 Accepted`) and `GET /uploads/status/{jobId}` for the authoritative upload outcome.
- For horizontally scaled multi-replica deployments:
  - **SignalR:** configure a Redis or Azure SignalR Service backplane.
  - **SSE:** replace `IUploadProgressStreamPublisher` and `IUploadProgressStreamSubscriber` in DI with a distributed pub/sub backplane (e.g., Redis Pub/Sub or `AdaskoTheBeAsT.Messaging.*`).

[⬅️ Cookbook Index](README.md) · [Next: 🧪 Non-Web Hosts, Custom Plugins & Testing ➡️](non-web-hosts-and-testing.md)
