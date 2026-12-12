# 🔁 Recipe: Resumable Uploads with Native Tus 1.0.0

> **TL;DR:** Accept large uploads over unreliable mobile, VPN, or corporate networks with pause/resume, per-chunk SHA-256 checksum verification, per-user session isolation, and automatic handoff into `UploadPipeline`.

## 🎯 When to use this recipe

- ✅ Users upload large files (tens of MiB to 2 GiB) over unstable connections.
- ✅ You want standard [Tus 1.0.0](https://tus.io/protocols/resumable-upload) clients (`tus-js-client`, Uppy, `tusdotnet`-compatible clients, iOS/Android SDKs) without pulling in third-party server dependencies.
- ✅ You still need every completed upload to pass MIME detection and malware scanning before touching final storage.

## 📦 Packages needed

```powershell
dotnet add package AdaskoTheBeAsT.FileTransfer.Source.Tus --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.DependencyInjection --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Detector.Libmagic --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Scanner.FileScan --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileScan.Engine.ClamAV --version 1.0.0
```

## 🔄 How Tus Finalization Works

```mermaid
sequenceDiagram
    participant C as 🧑‍💻 Tus Client
    participant T as 🔁 MapTusUpload
    participant D as 💾 DiskTusUploadStore
    participant P as 🛡️ UploadPipeline
    participant S as 🗄️ Storage Target

    C->>T: POST /uploads/tus (Upload-Length, Upload-Metadata)
    T->>D: Create owner-isolated session on disk
    T-->>C: 201 Created (Location + Upload-Expires)

    C->>T: PATCH /uploads/tus/{id} (Upload-Offset: 0, Upload-Checksum: sha256 ...)
    T->>D: Verify SHA-256 & append bytes
    T-->>C: 204 No Content (Upload-Offset: N)

    Note over C,T: 📶 Connection drops — client checks offset
    C->>T: HEAD /uploads/tus/{id}
    T-->>C: 200 OK (Upload-Offset: N)

    C->>T: PATCH /uploads/tus/{id} (final chunk)
    T->>D: Append final bytes
    T->>P: Run MIME detection + Malware scanning
    alt ✅ Valid & Clean
        P->>S: Atomic StoreAsync
        S-->>P: StorageReceipt
        T->>D: Remove completed session
        T-->>C: 204 No Content (Upload-Offset: Total)
    else 🚫 Spoofed MIME or Malware
        P-->>T: UploadRejectedException
        T->>D: Purge rejected session
        T-->>C: 415 / 422 JSON error
    end
```

## 🧩 Server Configuration

```csharp
using AdaskoTheBeAsT.FileTransfer;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileScan.Engine.ClamAV;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using AdaskoTheBeAsT.FileTransfer.Scanner.FileScan;
using AdaskoTheBeAsT.FileTransfer.Source.Tus;

builder.Services.AddFileScanClamAvEngine(clam =>
{
    clam.Host = "127.0.0.1";
    clam.Port = 3310;
    clam.MaximumFileBytes = 500L * 1024 * 1024;
});

builder.Services.AddFileTransfer(ft => ft
    .AddStaging("shared", new UploadStagingOptions
    {
        Directory = Path.Combine(dataRoot, "staging"),
    })
    .AddTusDiskStore("tus", new DiskTusUploadStoreOptions
    {
        Directory = Path.Combine(dataRoot, "tus-sessions"),
        ByteBudget = 20L * 1024 * 1024 * 1024, // 20 GiB total in-flight sessions
        MaxConcurrentSessions = 256,
    })
    .AddPipeline("large-videos", p => p
        .UseStaging("shared")
        .AllowMimeTypes("video/mp4", "application/pdf", "application/zip")
        .UseLibmagicMimeDetector()
        .UseFileScanEngine(new FileScanEngineUploadScannerOptions
        {
            MaximumFileBytes = 500L * 1024 * 1024,
        }))
    .AddDirectoryTarget("disk", Path.Combine(dataRoot, "final")));

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

app.MapTusUpload("/uploads/tus", new TusUploadEndpointOptions
{
    StoreName = "tus",
    PipelineName = "large-videos",
    TargetName = "disk",
    AuthorizationPolicy = "write-uploads",
    SessionExpiration = TimeSpan.FromHours(12),
});

app.Run();
```

## 🧑‍💻 Browser Client Example (`tus-js-client`)

```javascript
import * as tus from "tus-js-client";

export function uploadResumable(file, accessToken, onProgress) {
    return new Promise((resolve, reject) => {
        const upload = new tus.Upload(file, {
            endpoint: "/uploads/tus",
            chunkSize: 5 * 1024 * 1024, // 5 MiB chunks
            retryDelays: [0, 1000, 3000, 5000],
            headers: {
                Authorization: `Bearer ${accessToken}`,
            },
            metadata: {
                filename: file.name,
            },
            onProgress(bytesUploaded, bytesTotal) {
                onProgress(Math.round((bytesUploaded / bytesTotal) * 100));
            },
            onError: reject,
            onSuccess: () => resolve(upload.url),
        });

        upload.findPreviousUploads().then((previous) => {
            if (previous.length > 0) {
                upload.resumeFromPreviousUpload(previous[0]);
            }
            upload.start();
        });
    });
}
```

## 🛡️ Supported Tus 1.0.0 Capabilities

- ✅ `creation` and `creation-with-upload` (small files can finish in a single `POST`!)
- ✅ `termination` (`DELETE /uploads/tus/{id}` cleanly frees session bytes)
- ✅ `expiration` (`Upload-Expires` header + automatic expired session cleanup)
- ✅ `checksum` (`sha256` per-chunk verification via `Upload-Checksum`)
- ✅ **Owner isolation**: Sessions are bound to the authenticated caller's `ClaimTypes.NameIdentifier` so user A cannot `HEAD`, `PATCH`, or `DELETE` user B's upload session.
- ✅ **Restart recovery**: `DiskTusUploadStore` persists session metadata on disk so in-progress uploads survive app restarts.

## ⚠️ Common Gotchas

- **Reverse proxies (Nginx / YARP / Envoy)**: Forward `Tus-Resumable`, `Upload-Length`, `Upload-Offset`, `Upload-Metadata`, and `Upload-Checksum` headers, and disable response/request buffering for `PATCH`.
- **Single-node disk store vs multi-replica**: `DiskTusUploadStore` is designed for local or shared POSIX/SMB storage with sticky routing. For stateless multi-replica clusters without shared disks, implement `ITusUploadStore` over your preferred distributed store.

[⬅️ Cookbook Index](README.md) · [Next: ⚡ gRPC Streaming Transfers ➡️](grpc-streaming-transfers.md)
