# 📡 Recipe: Real-Time Progress with SignalR, Angular & React

> **TL;DR:** Stream live upload stages (`Receiving`, `CheckingMime`, `Scanning`, `Storing`, `Completed` / `Rejected`), **per-store + aggregated-average multi-storage progress**, and ready-made Angular & React upload components!

## 🎯 When to use this recipe

- ✅ You want rich upload progress bars showing network upload %, MIME/malware inspection steps, and backend storage transfer %.
- ✅ You use `CompositeUploadStorage` and want to display **individual progress per storage target** alongside the **overall average**.
- ✅ You want drop-in Angular or React upload controls from this repository's `frontend/` Nx workspace.

## 🔄 SignalR Events You Can Subscribe To

Connect to `/hubs/uploads` using the **same authenticated user (`ClaimTypes.NameIdentifier`)** as the HTTP upload request, and filter messages by the UUID sent in `X-Upload-Id`:

| SignalR Event | Arguments | When to use |
| --- | --- | --- |
| **`UploadProgressDetailed`** | `(operationId, stage, fileNumber, bytes, totalBytes, percentage)` | Primary event for batch/file progress bars (`percentage` is whole `0..100` or `null`) |
| **`UploadProgress`** | `(operationId, stage, fileNumber, bytes, totalBytes)` | Backwards-compatible 5-arg event (subscribe to only one of these two!) |
| **`UploadStorageTargetProgress`** | `(payload)` — `{ operationId, fileNumber, targetName, status, bytes, totalBytes, percentage, aggregatedAverageBytes, aggregatedAveragePercentage, error }` | Multi-storage fan-out: live **per-store progress + aggregated average** across all targets! |

## 🧑‍💻 JavaScript / TypeScript Client (Single + Multi-Storage Progress)

```javascript
import { HubConnectionBuilder } from "@microsoft/signalr";

export async function uploadWithLiveProgress(file, getAccessToken, handlers) {
    const operationId = crypto.randomUUID();
    const hub = new HubConnectionBuilder()
        .withUrl("/hubs/uploads", { accessTokenFactory: getAccessToken })
        .build();

    // Overall pipeline stages & aggregated storage %
    hub.on("UploadProgressDetailed", (id, stage, fileNumber, bytes, totalBytes, percentage) => {
        if (id === operationId) {
            handlers.onStage({ stage, fileNumber, bytes, totalBytes, percentage });
        }
    });

    // Per-store + aggregated-average progress when uploading to a composite target
    hub.on("UploadStorageTargetProgress", (evt) => {
        if (evt.operationId === operationId) {
            handlers.onStorageTarget?.({
                targetName: evt.targetName,
                status: evt.status, // "InProgress" | "Completed" | "Failed"
                percentage: evt.percentage,
                aggregatedAveragePercentage: evt.aggregatedAveragePercentage,
                error: evt.error,
            });
        }
    });

    await hub.start();
    try {
        const body = new FormData();
        // Send __uploadFileSizes first + X-Upload-Manifest: 1 for exact file-byte reception progress!
        body.append("__uploadFileSizes", JSON.stringify([file.size]));
        body.append("files", file);

        const response = await fetch("/uploads/stream", {
            method: "POST",
            headers: {
                Authorization: `Bearer ${await getAccessToken()}`,
                "X-Upload-Id": operationId,
                "X-Upload-Manifest": "1",
            },
            body,
        });

        if (!response.ok) {
            throw new Error(`Upload rejected: HTTP ${response.status}`);
        }
        return await response.json();
    } finally {
        await hub.stop();
    }
}
```

## 🔐 Securing JWT Auth on the SignalR Hub

Browser WebSockets pass JWTs via `?access_token=...`. Restrict query-string token reading **strictly to your hub path**, require HTTPS, and exclude query strings from access logs:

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

## 🎨 Running the Angular & React Nx Demos

This repository ships ready-made UI packages (`@adaskothebeast/upload-client`, `@adaskothebeast/angular/upload`, `@adaskothebeast/react/upload`) and two full demos in `frontend/`:

1. Start the sample API + ClamAV + YARA-X stack:
   ```powershell
   docker compose up --build
   ```
2. Start the Angular (`http://127.0.0.1:4200`) and/or React (`http://127.0.0.1:4201`) demo (Node.js 24.15+):
   ```powershell
   cd frontend
   npm ci
   npm run start:angular
   # In a second terminal:
   npm run start:react
   ```

In your own app, import `BufferedUpload`, `MultipartUpload`, `AsyncUpload`, or `HybridUpload` from `@adaskothebeast/angular/upload` or `@adaskothebeast/react/upload` and pass your endpoint URL, hub URL, and optional `accessToken` callback.

## ⚠️ Notes for Production Scale-Out

- SignalR events are **best-effort and never replayed** — always rely on the HTTP response status/body for the authoritative upload outcome.
- If multiple API replicas sit behind a load balancer, configure SignalR backplane scale-out (Redis or Azure SignalR Service) so progress emitted on instance A reaches a client connected to instance B.

[⬅️ Cookbook Index](README.md) · [Next: 🧪 Non-Web Hosts, Custom Plugins & Testing ➡️](non-web-hosts-and-testing.md)
