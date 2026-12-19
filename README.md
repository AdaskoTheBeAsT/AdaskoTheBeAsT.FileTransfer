# 📦 AdaskoTheBeAsT.FileTransfer

**One modular, security-first file transfer pipeline for .NET 10 and .NET 11.**

Compose named upload **sources** (`IFormFile`, streaming multipart, native Tus 1.0.0 resumable uploads, gRPC streaming, HotChocolate GraphQL `Upload`, or custom sources), named validation **pipelines** (private staging, single or parallel content-based MIME verification returning MIME type, canonical extension, and extension-match status via `Detector.Libmagic`, `Detector.FileSignatures`, or `Detector.ManagedCodeMimeTypes`, and single or multi-engine malware scanning via `Scanner.FileScan` supporting both in-process `IScanEngine` (ClamAV, YARA-X, YARA-X Remote, Composite) and remote `FileScan.WebApi`), **synchronous, async (Mode 2A/2B), direct-to-cloud (Mode 3), and hybrid upload workflows** with durable multi-pod job persistence (`JobStore.Dapper`) and messaging/webhook verdict pipelines (`AsyncScan`), and split named storage **targets** for both staged uploads (`IUploadStorage`) and zero-buffering streaming downloads (`IDownloadStorage`) across built-in local/mounted disk and all 16 Layer 0 `AdaskoTheBeAsT.Storage.*` providers (Azure Blob, SharePoint, OneDrive, AWS S3/R2/MinIO, SFTP, FTPS/FTP, direct SMB2/SMB3, WebDAV, Azure Files, Google Cloud Storage, Google Drive, Dropbox, Box, JFrog Artifactory, and NuGet v3 feeds), plus sequential or parallel composite multi-storage targets with per-store and aggregated-average progress and optional failover downloads. Every upload flows through the exact same zero-trust staged validation pipeline, and every download streams directly from storage with byte-range, ETag, and HTTP/gRPC security headers.

[🍳 Recipes](docs/recipes/README.md) · [🏛️ ADRs](docs/adr/README.md) · [Architecture](#architecture-at-a-glance) · [Quick start](#quick-start) · [MIME & Scanners](#choose-mime-detectors--malware-scanners) · [Upload sources](#choose-an-upload-source) · [Async & JobStore](#async-scanning-direct-uploads--durable-job-store) · [Storage targets](#choose-a-storage-target) · [Streaming downloads](#streaming-downloads) · [Live progress (SSE & SignalR)](#follow-live-progress-sse--signalr) · [v2.0 Migration](#upgrading-from-v1x-to-v200) · [Deployment](#deployment-checklist) · [Tests](#build-and-test) · [Package map](#package-map)

---

## 🍳 Recipe Cookbook & 🏛️ Architecture Decisions

Want a focused, copy-pasteable guide for your exact scenario — or the architectural rationale behind a design choice? Every recipe and ADR lives in `docs/`:

- **🍳 [Recipe Cookbook (`docs/recipes/`)](docs/recipes/README.md)** — 15 hands-on guides:
  - **Ingress:** [🚀 ASP.NET Core Quick Start](docs/recipes/quickstart-aspnet-core.md) · [🔁 Tus 1.0.0 Resumable](docs/recipes/tus-resumable-uploads.md) · [⚡ gRPC Streaming](docs/recipes/grpc-streaming-transfers.md) · [🔮 HotChocolate GraphQL](docs/recipes/graphql-hotchocolate-uploads.md)
  - **Verification & Async:** [🔬 MIME Detection & Extension Checks](docs/recipes/mime-detection-and-extension-validation.md) · [🦠 ClamAV + YARA-X Parallel Scanning](docs/recipes/malware-scanning-clamav-yarax.md) · [⚡ Async Scanning (Mode 2A/2B), Direct-to-Cloud (Mode 3) & Hybrid Routing](docs/recipes/async-scanning-and-direct-uploads.md)
  - **Storage & HA:** [☁️ Cloud Object Storage](docs/recipes/cloud-object-storage.md) · [📂 Cloud Drives](docs/recipes/cloud-drives-and-collaboration.md) · [🔌 Enterprise Protocols & Shares](docs/recipes/enterprise-protocols-and-shares.md) · [📦 Artifactory & NuGet v3](docs/recipes/artifact-registries-artifactory-nuget.md) · [🔀 Multi-Storage Fan-Out & Failover](docs/recipes/multi-storage-fanout-and-failover.md)
  - **Downloads, UX & Testing:** [🌊 Streaming Downloads & IDOR Guard](docs/recipes/streaming-downloads-and-idor-protection.md) · [📡 SSE, SignalR, Angular & React](docs/recipes/realtime-progress-signalr-and-frontends.md) · [🧪 Non-Web Hosts, Plugins & Testing](docs/recipes/non-web-hosts-and-testing.md)
- **🏛️ [Architecture Decision Records (`docs/adr/`)](docs/adr/README.md)** — 21 ADRs (`0001`–`0021`) documenting every major architectural, security, packaging, multi-storage, FileScan consolidation, async/direct upload, Dapper job store, pluggable SSE/SignalR notification transports, and verification decision.
- **📋 [Storage Provider Reference (`docs/storage-providers.md`)](docs/storage-providers.md)** — conditional create/rollback guarantees and live S3/R2/MinIO contract testing.

---

## Architecture at a glance

Every byte crosses a strict **Stage -> Inspect -> Commit** boundary. Nothing touches final storage until every file in the batch passes content-based MIME sniffing **and** malware scanning.

```mermaid
flowchart LR
    subgraph Sources["📥 Upload Sources"]
        direction TB
        S1["📝 Buffered Form<br/>(AspNetCore IFormFile)"]
        S2["🌊 Streaming Multipart<br/>(Source.Multipart)"]
        S3["🔁 Tus 1.0.0 Resumable<br/>(Source.Tus)"]
        S4["⚡ gRPC Streaming<br/>(Source.Grpc)"]
        S5["🔮 GraphQL Upload<br/>(Source.HotChocolate)"]
        S6["🧩 Custom Source<br/>(IHttpUploadSource)"]
    end

    subgraph Gate["🛡️ Zero-Trust Validation Pipeline"]
        direction TB
        Auth["🔐 Auth & Policy Check"]
        Stage["📦 Private Staging<br/>(Admission Budget & Limits)"]
        Mime{"🔬 Single / Parallel MIME Detectors<br/>(Libmagic · FileSignatures · ManagedCode)"}
        Scan{"🦠 Malware Scanning via Scanner.FileScan<br/>(ClamAV · YARA-X · Composite · Remote WebApi)"}
        AllOk{"✅ Every File<br/>in Batch Valid?"}
        Reject["🚫 Reject Batch<br/>🧹 Purge Staging"]
        Auth --> Stage --> Mime
        Mime -->|"✅ Allowed"| Scan
        Mime -->|"❌ Spoofed / Blocked"| Reject
        Scan -->|"✅ Clean"| AllOk
        Scan -->|"☠️ Infected / Error"| Reject
        AllOk -->|"🔁 Next File"| Mime
    end

    subgraph Targets["🗄️ Storage Targets (Built-in Disk + AdaskoTheBeAsT.Storage.* Bridge)"]
        direction TB
        T1["💾 Local & Mounted Disk<br/>(Built-in Directory · FileSystem)"]
        T2["☁️ Cloud Object Storage<br/>(Azure Blob · AWS S3/R2/MinIO · GCS)"]
        T3["📂 Cloud Drives & Libraries<br/>(SharePoint · OneDrive · GDrive · Dropbox · Box)"]
        T4["🔌 Protocols & File Shares<br/>(SFTP · FTPS/FTP · SMB2/3 · WebDAV · Azure Files)"]
        T5["📦 Artifact Registries & Composite HA<br/>(Artifactory · NuGet v3 · Parallel Multi-Storage)"]
    end

    Hub["📡 Notification Transports<br/>SSE · SignalR · Custom"]

    S1 & S2 & S3 & S4 & S5 & S6 --> Auth
    AllOk -->|"🚀 Commit Verified Files"| T1 & T2 & T3 & T4 & T5
    Stage -.->|"📊 Receiving"| Hub
    Mime -.->|"🔬 CheckingMime"| Hub
    Scan -.->|"🦠 Scanning"| Hub
    AllOk -.->|"🚀 Storing / Completed"| Hub
```

In addition to synchronous Mode 1 uploads (`200 OK`), the same staged pipeline and storage bridge power **Mode 2A** (in-process deferred worker returning `202 Accepted` with zero-egress server-side promotion), **Mode 2B** (distributed `FileScan.Worker` queues and HMAC webhooks via `AsyncScan` + `AdaskoTheBeAsT.Messaging.*`), **Mode 3** (direct-to-cloud presigned uploads + storage events), and **hybrid size-threshold routing**, with optional durable multi-pod job state via `JobStore.Dapper`.

### Atomic staging & best-effort rollback

MIME detection, malware scanning (`Scanner.FileScan`), and the storage target all read the exact same privately staged file (eliminating TOCTOU races and giving targets like SharePoint, OneDrive, and Box an exact per-file byte length even when the request has no `Content-Length`).

```mermaid
flowchart TD
    In["📨 Verified Batch Ready"] --> Write1["📝 File 1: Write .partial / Session"]
    Write1 --> Commit1["🔒 Atomic No-Overwrite Commit<br/>(IfNoneMatch · Overwrite:F · ReplaceIfExists=false)"]
    Commit1 --> Receipt1["🧾 Capture StorageReceipt<br/>(ID + ETag / Generation / Rev)"]
    Receipt1 --> Write2["📝 File 2: Write .partial / Session"]
    Write2 --> Check2{"💥 Write or Commit<br/>Succeeded?"}
    Check2 -->|"✅ Yes"| Done["🎉 Return Receipts + Fields<br/>🧹 Delete Private Staging"]
    Check2 -->|"❌ Failed / Canceled"| Cleanup2["🧹 Abort Session / Delete .partial"]
    Cleanup2 --> Rollback1["↩️ Best-Effort Rollback<br/>DeleteAsync(Receipt 1)"]
    Rollback1 --> Purge["🧹 Purge Staging & Surface Error"]
```

Staged files are cleaned up after success, rejection, or cancellation. If a later storage write fails, the pipeline calls `DeleteAsync` on earlier confirmed receipts. That is **best-effort rollback**, not a distributed cloud transaction—monitor rollback errors and reconcile writes whose outcome is uncertain.

---

## Quick start

**1. Add the packages to an existing ASP.NET Core app.** The local disk target is already included in core; cloud/protocol storage targets come from `AdaskoTheBeAsT.Storage.*` and scan engines from `AdaskoTheBeAsT.FileScan.*` on NuGet.org. Install `Notification.Sse` and/or `Notification.SignalR` if you want live push progress (omit both for polling-only or gRPC streaming). When developing locally against this repository, run `dotnet pack -c Release -o artifacts` to generate all 15 `.nupkg` packages and restore from `artifacts/` alongside NuGet.org.

```powershell
dotnet add package AdaskoTheBeAsT.FileTransfer.AspNetCore --version 2.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.DependencyInjection --version 2.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Source.Multipart --version 2.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Scanner.FileScan --version 2.0.0
dotnet add package AdaskoTheBeAsT.FileScan.Engine.ClamAV --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Detector.Libmagic --version 2.0.0
# Optional live progress transport(s) — install SSE, SignalR, or both:
dotnet add package AdaskoTheBeAsT.FileTransfer.Notification.Sse --version 2.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Notification.SignalR --version 2.0.0
```

**2. Start a local scanner.** This example assumes the ASP.NET Core app runs on the host. Wait for `clamd` to finish loading its signatures before uploading. Only the host loopback interface is exposed.

```powershell
docker run --rm --name uploads-clamd -p 127.0.0.1:3310:3310 clamav/clamav:1.4
```

**3. Register sources, pipelines, targets, notification transports, and routes.** Add this to `Program.cs` in an app that already configures bearer authentication. The authenticated principal must have a unique `ClaimTypes.NameIdentifier` and a `permission=files.write` claim for this example policy.

```csharp
using AdaskoTheBeAsT.FileTransfer;
using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileScan.Engine.ClamAV;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using AdaskoTheBeAsT.FileTransfer.Notification.SignalR;
using AdaskoTheBeAsT.FileTransfer.Notification.Sse;
using AdaskoTheBeAsT.FileTransfer.Scanner.FileScan;
using AdaskoTheBeAsT.FileTransfer.Source.Multipart;

// Add to the service registration in your existing ASP.NET Core app.
var dataRoot = builder.Configuration["Uploads:DataRoot"]
    ?? throw new InvalidOperationException("Set Uploads:DataRoot to a private directory outside the web root.");
var clamHost = builder.Configuration["Uploads:ClamAvHost"] ?? "127.0.0.1";
var clamPort = builder.Configuration.GetValue("Uploads:ClamAvPort", 3310);

builder.Services.AddAuthorizationBuilder()
    .AddPolicy("write-uploads", policy => policy.RequireClaim("permission", "files.write"));

builder.Services.AddFileScanClamAvEngine(clam =>
{
    clam.Host = clamHost;
    clam.Port = clamPort;
    clam.MaximumFileBytes = 25L * 1024 * 1024;
});

builder.Services.AddFileTransfer(ft => ft
    .AddAspNetCoreEndpoints()
    .AddSseUploadNotifications()      // Optional: Server-Sent Events transport
    .AddSignalRUploadNotifications()  // Optional: SignalR transport
    .AddStaging("shared", new UploadStagingOptions { Directory = Path.Combine(dataRoot, "staging") })
    .AddBufferedFormSource("form")
    .AddStreamingMultipartSource("stream")
    .AddPipeline("documents", p => p
        .UseStaging("shared")
        .AllowMimeTypes("text/plain", "application/pdf", "image/png")
        .UseLibmagicMimeDetector()
        .UseFileScanEngine())
    .AddDirectoryTarget("disk", Path.Combine(dataRoot, "final")));

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

app.MapSseUploadNotifications("/events/uploads", "write-uploads").DisableRequestTimeout();
app.MapSignalRUploadNotifications("/hubs/uploads").DisableRequestTimeout();
app.MapValidatedUpload("/uploads/form", new UploadEndpointOptions
{
    SourceName = "form",
    PipelineName = "documents",
    TargetName = "disk",
    AuthorizationPolicy = "write-uploads",
});
app.MapValidatedUpload("/uploads/stream", new UploadEndpointOptions
{
    SourceName = "stream",
    PipelineName = "documents",
    TargetName = "disk",
    AuthorizationPolicy = "write-uploads",
});
app.Run();
```

Set `Uploads__DataRoot` (or `Uploads:DataRoot` in your app configuration) before starting the app. The example declares a **25 MiB scanner cap**; match it to what your daemon can actually scan. The sample allows `text/plain` so you can try a plain-text file. Narrow the allowlist to your application's requirements.

`AddFileTransfer(...)` builds a unified, duplicate-checked registry of named **staging** directories, **sources**, **pipelines**, and **targets**. `MapValidatedUpload` validates at startup that the referenced source, pipeline (including its shared staging registration), and target exist. Use `ReplaceSource`, `ReplacePipeline`, `ReplaceStaging`, and `ReplaceTarget` in tests when overriding registrations. Custom minimal APIs or MVC controllers can also inject `IHttpUploadExecutor` directly without `MapValidatedUpload`.

**4. Upload a file.** Set `$baseUrl` to the app's URL, `$token` to a valid bearer token, and `$file` to the path to a text file. `curl` constructs the multipart body and its boundary.

```powershell
$uploadId = [guid]::NewGuid().ToString("D")
curl.exe --fail-with-body `
  -H "Authorization: Bearer $token" `
  -H "X-Upload-Id: $uploadId" `
  -F "files=@$file" `
  -F "tag=demo" `
  "$baseUrl/uploads/stream"
```

A `200` response contains `files` and `fields`. Each entry in `files` contains the detected MIME type and length under `file`, plus a storage receipt under `storage`. Use `storage.id` as the backend identifier. The original filename is untrusted display metadata, not a path.

| HTTP status | What to check |
| --- | --- |
| `400` | Missing or invalid `X-Upload-Id`, malformed input, or a form that exceeds the buffered parser's limits |
| `401` / `403` | Bearer token and authorization policy |
| `413` | File, batch, request, or hosting limit |
| `415` | Request isn't `multipart/form-data`, or the detected MIME type isn't allowed |
| `422` | The scanner detected malware or couldn't finish inspecting the file |
| `503` | Scanner unavailable or staging at capacity |

Pipeline rejections typically include an `error` code such as `MimeNotAllowed` or `ScanIncomplete`. Authentication and hosting layers can reject a request before the pipeline runs.

---

## Choose MIME detectors & malware scanners

Every MIME detector reports three fields via `DetectResultAsync` (and propagates them onto `ValidatedUpload`): the detected `MimeType`, canonical `Extension`, and `ExtensionMatchesMimeType` comparing the uploaded file name's extension against the detected MIME type. Call `.RequireMimeExtensionMatch()` (or set `UploadMimePolicyOptions.RequireExtensionMatch = true`) to reject uploads whose extension is missing or mismatched.

Pick a single `Detector.*` package with `Use*MimeDetector(...)`, or combine multiple detectors sequentially or in parallel using `Add*MimeDetector(...)` + `UseParallelMimeDetectors()` + `UseMimeDetectionStrategy(...)` (`Unanimous`, `Consensus`, or `FirstDetected`):

| Detector | Package | Runtime | Pipeline extensions | Notes |
| --- | --- | --- | --- | --- |
| `LibmagicUploadMimeDetector` | `AdaskoTheBeAsT.FileTransfer.Detector.Libmagic` | Native (`libmagic`) | `UseLibmagicMimeDetector` / `AddLibmagicMimeDetector` | Broadest format database including `text/plain` and scripts; requires platform-compatible native `libmagic` |
| `FileSignaturesUploadMimeDetector` | `AdaskoTheBeAsT.FileTransfer.Detector.FileSignatures` | Pure managed (.NET) | `UseFileSignaturesMimeDetector` / `AddFileSignaturesMimeDetector` | Strong binary, archive, Office Open XML, and legacy CFB signatures with optional custom `Formats` allowlist and hardened OOXML manifest bounds; returns `null` for plain text |
| `ManagedCodeMimeTypesUploadMimeDetector` | `AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes` | Pure managed (.NET, zero transitive NuGet deps) | `UseManagedCodeMimeTypesMimeDetector` / `AddManagedCodeMimeTypesMimeDetector` | Zero-dependency managed detection covering binary headers, OPC/OOXML, CFB, RIFF/ISOBMFF, and text/XML/JSON heuristics |

All malware scanning flows through the unified Layer 2 adapter package `AdaskoTheBeAsT.FileTransfer.Scanner.FileScan` ([ADR 0019](docs/adr/0019-consolidate-malware-scanners-on-filescan.md)), supporting both **in-process Layer 2 `IScanEngine`** implementations (no separate `FileScan.WebApi` server required) and **remote `FileScan.WebApi`** HTTP scanning:

| Scanner | Mode | Underlying Layer 2 Component | Pipeline extensions | Notes |
| --- | --- | --- | --- | --- |
| `FileScanEngineUploadScanner` | In-process `IScanEngine` | `FileScan.Engine.ClamAV`, `Engine.YaraX`, `Engine.YaraX.Remote`, `Engine.Composite` | `UseFileScanEngine` / `AddFileScanEngine` (generic & factory overloads) | Uses `IScanEngine.ScanLocalFileAsync` fast path (ClamAV `:ro` mount `zSCAN`, native YARA-X mmap, `CompositeScanEngine` shared handles) |
| `FileScanUploadScanner` | Remote HTTP/HTTPS | `AdaskoTheBeAsT.FileScan.Client.Http` -> `FileScan.WebApi` | `UseFileScanScanner` / `AddFileScanScanner` | Resilient HTTP client with optional Entra ID M2M auth and server-side `ScanReferenceAsync` (`StagedStoreName`) |

```csharp
// Example: parallel MIME detectors + in-process FileScan Composite engine (ClamAV + YARA-X Remote)
builder.Services.AddFileScanClamAvEngine(clam =>
{
    clam.Host = clamHost;
    clam.Port = clamPort;
    clam.MaximumFileBytes = 25L * 1024 * 1024;
});
builder.Services.AddFileScanYaraXRemoteHttpEngine(
    yara => yara.Url = yaraXUrl,
    engine => engine.MaximumFileBytes = 25L * 1024 * 1024);
builder.Services.AddFileScanCompositeEngine();

builder.Services.AddFileTransfer(ft => ft
    .AddPipeline("documents", p => p
        .UseStaging("shared")
        .AllowMimeTypes("text/plain", "application/pdf", "image/png")
        .RequireMimeExtensionMatch()
        .AddLibmagicMimeDetector()
        .AddManagedCodeMimeTypesMimeDetector()
        .UseParallelMimeDetectors()
        .UseMimeDetectionStrategy(UploadMimeDetectionStrategy.Consensus)
        .UseFileScanEngine(new FileScanEngineUploadScannerOptions
        {
            MaximumFileBytes = 25L * 1024 * 1024,
        })));
```

---

## Choose an upload source

```mermaid
flowchart TD
    Pick{"🧭 Which upload protocol fits your client?"}
    Pick -->|"📝 Small browser forms (≤ 32 MiB)"| Buf["📋 Buffered Form<br/>AspNetCore IFormFile"]
    Pick -->|"🌊 Large HTTP uploads (up to 2 GiB)"| Str["🚀 Streaming Multipart<br/>Source.Multipart + Manifest"]
    Pick -->|"📶 Unstable networks / pause & resume"| Tus["🔁 Tus 1.0.0 Resumable<br/>Source.Tus + SHA-256 chunks"]
    Pick -->|"⚡ Service-to-service / HTTP/2"| Grpc["📡 gRPC Streaming<br/>Source.Grpc (Unary & Bidi Progress)"]
    Pick -->|"🔮 GraphQL APIs"| Gql["🧩 HotChocolate Upload Scalar<br/>Source.HotChocolate (IFile)"]
```

| Source | Package | Registration | Default per file | Default batch |
| --- | --- | --- | ---: | ---: |
| `BufferedFormUploadSource` | `AdaskoTheBeAsT.FileTransfer.AspNetCore` | `AddBufferedFormSource("form")` | 32 MiB | 64 MiB |
| `StreamingMultipartUploadSource` | `AdaskoTheBeAsT.FileTransfer.Source.Multipart` | `AddStreamingMultipartSource("stream")` | 2 GiB | 2 GiB |
| Tus 1.0.0 resumable uploads | `AdaskoTheBeAsT.FileTransfer.Source.Tus` | `AddTusDiskStore("tus", ...)` + `MapTusUpload(...)` | 2 GiB | Single file / session |
| gRPC streaming (`FileTransferUpload` + `IGrpcUploadExecutor`) | `AdaskoTheBeAsT.FileTransfer.Source.Grpc` | `AddGrpcUploadService(...)` / `AddGrpcUploads()` + `MapGrpcValidatedUpload()` | 2 GiB | 2 GiB |
| HotChocolate GraphQL `Upload` scalar | `AdaskoTheBeAsT.FileTransfer.Source.HotChocolate` | `AddHotChocolateUploads(...)` + `AddFileTransferUploads()` | 2 GiB | 2 GiB |
| Custom `IHttpUploadSource` | Your app or plugin | `AddSource<T>("custom")` | Configurable | Configurable |

The request allowance is the batch limit plus **1 MiB** for multipart overhead. The effective per-file limit is the lower of the configured route and scanner caps. Hosting and storage can impose lower limits too. All sources write through private staging. Don't access `Request.Form` or bind files in middleware before these routes; buffered form mode also requires a server whose request body limit the route can set.

Streaming clients may send `X-Upload-Manifest: 1` and put a text field named `__uploadFileSizes` **first** in the multipart body. Its value is a JSON array of positive file sizes in bytes, in the same order as the file parts (e.g. `[512,2048]`). This lets SignalR show progress over file bytes, independently of HTTP `Content-Length`. The array is not returned as a form field. Actual reads and writes still enforce the normal limits, and a missing, invalid, or inconsistent manifest rejects the request before inspection or final storage. Buffered forms measure `IFormFile.Length` during parsing and continue to use the overall HTTP body length for live reception progress.

### 🔁 Tus 1.0.0 resumable uploads (`Source.Tus`)

Zero-dependency native Tus 1.0.0 protocol implementation supporting `creation`, `creation-with-upload`, `termination`, `expiration`, and `checksum` (`sha256`), with per-user owner isolation, disk-backed restart recovery, byte/session budgets, and automatic finalization through `UploadPipeline`:

```mermaid
sequenceDiagram
    participant C as 🧑‍💻 Tus Client
    participant T as 🔁 Tus Endpoint
    participant D as 💾 DiskTusUploadStore
    participant P as 🛡️ UploadPipeline
    participant S as 🗄️ Storage Target

    C->>T: 🆕 POST /uploads/tus (Upload-Length + Metadata)
    T->>D: 🗂️ Create owner-scoped session
    T-->>C: ✨ 201 Created (Location + Upload-Expires)

    C->>T: 📤 PATCH chunk 1 (Upload-Offset: 0, SHA-256)
    T->>D: 🔐 Verify SHA-256 & append bytes
    T-->>C: 📍 204 No Content (Upload-Offset: N)

    Note over C,T: 📶 Network drops, client resumes cleanly
    C->>T: 🔍 HEAD /uploads/tus/{id}
    T-->>C: 📍 200 OK (Upload-Offset: N)

    C->>T: 📤 PATCH final chunk (Upload-Offset: N, SHA-256)
    T->>D: 🧱 Append final bytes
    T->>P: 🔬 MIME Detector + 🦠 FileScan
    alt ✅ Clean & Allowed
        P->>S: 🚀 Atomic Store
        S-->>P: 🧾 StorageReceipt
        P-->>T: ✅ Committed
        T->>D: 🧹 Clean session
        T-->>C: 🎉 204 No Content (Upload-Offset: Total)
    else 🚫 Spoofed MIME or Malware
        P-->>T: ❌ UploadRejectedException
        T->>D: 🧹 Delete session
        T-->>C: 🚫 415 / 422 Error JSON
    end
```

```csharp
using AdaskoTheBeAsT.FileTransfer.Source.Tus;

builder.Services.AddFileTransfer(ft => ft
    .AddTusDiskStore("tus", new DiskTusUploadStoreOptions
    {
        Directory = Path.Combine(dataRoot, "tus-sessions"),
        ByteBudget = 10L * 1024 * 1024 * 1024,
        MaxConcurrentSessions = 256,
    })
    .AddPipeline("documents", /* ... */)
    .AddDirectoryTarget("disk", Path.Combine(dataRoot, "final")));

app.MapTusUpload("/uploads/tus", new TusUploadEndpointOptions
{
    StoreName = "tus",
    PipelineName = "documents",
    TargetName = "disk",
    AuthorizationPolicy = "write-uploads",
});
```

### ⚡ gRPC streaming uploads & downloads (`Source.Grpc`)

Ships both a turnkey `adaskothebeast.filetransfer.v1.FileTransferUpload` service (`Upload` client-streaming, `UploadWithProgress` bidirectional streaming with `upload-error` trailers, and `Download` server-streaming with `metadata` first frame + 64 KiB `data` chunks + `download-error` trailers) and `IGrpcUploadExecutor` / `IGrpcDownloadExecutor` for bring-your-own `.proto` contracts:

```csharp
using AdaskoTheBeAsT.FileTransfer.Source.Grpc;

builder.Services.AddFileTransfer(ft => ft
    .AddGrpcUploadService(o =>
    {
        o.PipelineName = "documents";
        o.TargetName = "disk";
        o.DownloadTargetName = "disk";
        o.AuthorizationPolicy = "write-uploads";
    })
    .AddPipeline("documents", /* ... */)
    .AddDirectoryTarget("disk", Path.Combine(dataRoot, "final")));

app.MapGrpcValidatedUpload();
```

### 🔮 HotChocolate GraphQL uploads (`Source.HotChocolate`)

Integrates HotChocolate 16's `Upload` scalar (`IFile`) and multipart request spec with `IHotChocolateUploadExecutor` and `HotChocolateUploadErrorFilter` (mapping `UploadRejectedException` into coded `FILE_TRANSFER_*` GraphQL errors without leaking internals):

```csharp
using AdaskoTheBeAsT.FileTransfer.Source.HotChocolate;

builder.Services.AddFileTransfer(ft => ft
    .AddHotChocolateUploads(o =>
    {
        o.PipelineName = "documents";
        o.TargetName = "disk";
    })
    .AddPipeline("documents", /* ... */)
    .AddDirectoryTarget("disk", Path.Combine(dataRoot, "final")));

builder.Services
    .AddGraphQLServer()
    .AddFileTransferUploads()
    .AddMutationType<Mutation>();
```

---

## Async scanning, direct uploads & durable job store

When malware scanning latency or large files should not hold open HTTP requests, decouple ingestion from scanning across three asynchronous modes (plus hybrid sync/async size-threshold routing) documented in [ADRs 0016–0020](docs/adr/README.md) and the [Async Scanning & Direct Uploads recipe](docs/recipes/async-scanning-and-direct-uploads.md):

| Mode | Packages | How it works | Endpoints / DI extensions |
| --- | --- | --- | --- |
| **Mode 1 — Sync** | `AspNetCore` | Stage, MIME check, scan, and commit inline (`200 OK`) | `MapValidatedUpload` |
| **Mode 2A — Deferred worker** | `AspNetCore` | MIME-check & write to `quarantine`, return `202 Accepted`, scan & promote asynchronously via `UploadProcessingWorker` (zero-egress `IServerSideCopyStorage` when supported) | `AddAsyncUploadProcessing`, `MapAsyncValidatedUpload`, `MapHybridValidatedUpload`, `MapUploadStatus`, `MapUploadCancel` |
| **Mode 2B — Distributed `FileScan.Worker`** | `AspNetCore` + `AsyncScan` + `AdaskoTheBeAsT.Messaging.*` | Dispatch `ScanJob` messages to external `FileScan.Worker` fleets; consume `ScanJobResult` verdicts from queues or HMAC-SHA256 webhooks with multi-engine quorum evaluation & domain events | `AddMessagingAsyncScanDispatcher`, `AddFileScanVerdictProcessor`, `AddFileScanVerdictConsumer`, `MapFileScanVerdictWebhook`, `AddMessagingUploadEventPublisher` |
| **Mode 3 — Direct-to-cloud** | `AspNetCore` + `AsyncScan` + `IPresignedUploadStorage` (`Storage.*`) | Mint presigned quarantine upload URLs, then trigger scanning via explicit completion endpoint or cloud bucket notifications (S3, Azure Blob, GCS) | `MapDirectUploadNegotiation`, `MapDirectUploadComplete`, `AddStorageEventDirectUploadConsumer` |
| **Durable multi-pod job store** | `JobStore.Dapper` + your ADO.NET driver | Replaces default `InMemoryUploadJobStore` (`IUploadJobStore`, `IUploadJobReader`, `IUploadJobWriter`, `IUploadJobQueryStore`) with atomic row-version CAS across **SQLite, SQL Server, PostgreSQL, MySQL, and Oracle** | `AddDapperUploadJobStore`, `DapperUploadJobSchemaInitializer` |

```csharp
using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.AsyncScan;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileTransfer.JobStore.Dapper;
using Npgsql;

builder.Services.AddFileTransfer(ft => ft
    .AddAspNetCoreEndpoints()
    .AddAsyncUploadProcessing()
    .AddMessagingAsyncScanDispatcher(o => o.ScanJobPublisherName = "scan-jobs")
    .AddFileScanVerdictConsumer(o => o.VerdictSourceName = "scan-verdicts")
    .AddMessagingUploadEventPublisher(o => o.PublisherName = "upload-events")
    .AddDirectoryTarget("quarantine", Path.Combine(dataRoot, "quarantine"))
    .AddDirectoryTarget("final", Path.Combine(dataRoot, "final")));

// Persist upload jobs across horizontally scaled pods (SQLite, SQL Server, PostgreSQL, MySQL, Oracle):
builder.Services.AddDapperUploadJobStore(
    () => new NpgsqlConnection(builder.Configuration.GetConnectionString("UploadJobs")),
    PostgreSqlDapperUploadJobSqlDialect.Instance,
    options =>
    {
        options.SchemaName = "uploads";
        options.MaxOptimisticConcurrencyRetries = 16;
    });

var app = builder.Build();
await app.Services.GetRequiredService<DapperUploadJobSchemaInitializer>().EnsureSchemaAsync();

app.MapHybridValidatedUpload("/uploads/hybrid", o =>
{
    o.SourceName = "stream";
    o.PipelineName = "documents";
    o.QuarantineTargetName = "quarantine";
    o.DestinationTargetName = "final";
    o.AuthorizationPolicy = "write-uploads";
});
app.MapUploadStatus("/uploads/status/{jobId}", "write-uploads");
app.MapUploadCancel("/uploads/{jobId}/cancel", "write-uploads");
app.MapFileScanVerdictWebhook("/webhooks/filescan/verdict", o => o.Secret = webhookSecret);
```

---

## Run the frontend demos

The `frontend/` directory contains three standalone **Nx 24.1 + Yarn 4.19.0** workspaces (Angular, React, and Vue). Each workspace exposes a publishable framework library (`@adaskothebeast/file-transfer-angular`, `@adaskothebeast/file-transfer-react`, `@adaskothebeast/file-transfer-vue`) and **8 layout apps** (`ui-list`, `ui-matrix`, `ui-cards`, `ui-board`, `ui-split`, `ui-inbox`, `ui-swipe`, `ui-activity`) plus `ui-e2e` for Playwright. Every app supports both an interactive **Simulated batch** mode and a **Live Upload API** mode (SSE, SignalR, or HTTP polling across buffered form, streaming multipart, async Mode 2A, and hybrid routes) with runtime `env-config` and production `.gz` / `.br` / `.zst` pre-compression:

| Workspace | Publishable npm package | Dev ports (`ui-list` .. `ui-activity`) | Start command example |
| --- | --- | --- | --- |
| [`frontend/angular`](frontend/angular) | `@adaskothebeast/file-transfer-angular` | `http://localhost:4200` – `4207` | `yarn start:list` |
| [`frontend/react`](frontend/react) | `@adaskothebeast/file-transfer-react` | `http://localhost:4210` – `4217` | `yarn start:list` |
| [`frontend/vue`](frontend/vue) | `@adaskothebeast/file-transfer-vue` | `http://localhost:4220` – `4227` | `yarn start:list` |

From the repository root run `docker compose up --build`. The stack starts the [.NET minimal API](samples/UploadApi) alongside ClamAV and YARA-X (`adaskothebeast/yarax-webapi:chiseled`, running both scanners in parallel; optional `sidecar`, `async-composite`, and `async-split` profiles add `filescan-webapi` and `filescan-worker`), waits for ClamAV, and publishes only the API on `127.0.0.1:53921`. It keeps uploads and scanner signatures in named volumes. The API uses a local-only demo cookie minted by `/demo/session`; replace it with real authentication before deployment.

With Node.js 24.15+ (each workspace bundles Yarn 4.19.0 in `.yarn/releases/`), run inside any of the three workspaces (`angular`, `react`, or `vue`):

```powershell
cd frontend/angular   # or frontend/react or frontend/vue
yarn install
yarn start:list       # or start:matrix, start:cards, start:board, start:split, start:inbox, start:swipe, start:activity
```

All apps proxy `/demo`, `/uploads`, `/events`, and `/hubs` (WebSockets) to `http://127.0.0.1:53921`. Try a non-empty plain text, PNG, or PDF file. Run `yarn build` to produce production bundles with `.gz`, `.br`, and `.zst` pre-compressed assets (leaving runtime `env-config*.js` uncompressed), `yarn build:lib` to build the publishable library package under `dist/libs/`, `yarn lint`, `yarn test`, and (for React and Vue) `yarn typecheck`. If you already run `clamd` locally, you can start the API outside Docker with `dotnet run --project samples/UploadApi -- --urls http://127.0.0.1:53921`.
### Local Entra ID stack & offline scanner signature caching (`compose.entra.yaml`)

For testing with **Microsoft Entra ID** (both BFF OIDC Cookie and SPA MSAL PKCE + JWT Bearer), host-mounted intermediate (quarantine) and final folders, and all three frontends in Docker, use `compose.entra.yaml` (full walkthrough in [`docs/local-docker-entra.md`](docs/local-docker-entra.md)).

Both `compose.yaml` and `compose.entra.yaml` support **persistent signature/rule caching with automatic updates disabled by default** so container restarts and rebuilds do not hit ClamAV CDN (`429`) or GitHub API (`60 req/hr`) rate limits:

1. **Initial run — download all ClamAV signatures and all YARA Forge (`Full`) rules once:**
   - **ClamAV:** On an empty cache (no `main.cvd` yet), `clamav/clamav:1.4` automatically performs one initial `freshclam` download even when `CLAMAV_NO_FRESHCLAMD=true`, then skips the background `freshclam` daemon.
   - **YARA-X:** Enable `YARAX_FORGE_AUTO_UPDATE=true` once so `yarax` downloads and compiles the full YARA Forge package (`yara-forge-full.yrxc` + `yara-forge-manifest.json`) into `./local-stores/yarax-rules` (or your configured `YARAX_RULES_SOURCE`):
   ```powershell
   # PowerShell (use compose.yaml instead of compose.entra.yaml if running the demo stack)
   $env:YARAX_FORGE_AUTO_UPDATE='true'
   docker compose -f compose.entra.yaml up -d clamd yarax
   docker compose -f compose.entra.yaml logs -f yarax   # wait for "Synced YARA Forge rules (Full, ...)", then Ctrl+C
   ```
   ```bash
   # Bash / Linux / macOS
   YARAX_FORGE_AUTO_UPDATE=true docker compose -f compose.entra.yaml up -d clamd yarax
   docker compose -f compose.entra.yaml logs -f yarax
   ```
2. **Disable automatic updates for normal offline runs (default):**
   Clear the temporary shell variable (both `CLAMAV_NO_FRESHCLAMD=true` and `YARAX_FORGE_AUTO_UPDATE=false` are the defaults) and recreate `yarax`:
   ```powershell
   Remove-Item Env:YARAX_FORGE_AUTO_UPDATE -ErrorAction SilentlyContinue
   docker compose -f compose.entra.yaml up -d --build
   ```
   Both scanners now load directly from cache with **zero** outbound requests on restarts. Always stop with `docker compose -f compose.entra.yaml down` (without `-v`, which removes named volumes).
3. **Refresh manually or re-enable automatic updates later:**
   - **One-off manual refresh:** run `docker compose -f compose.entra.yaml exec clamd freshclam` for ClamAV, or re-run Step 1 with `YARAX_FORGE_AUTO_UPDATE=true` (followed by Step 2) for YARA-X.
   - **Re-enable ongoing auto-updates:** set `CLAMAV_NO_FRESHCLAMD=false` (`FRESHCLAM_CHECKS=1`), `YARAX_FORGE_AUTO_UPDATE=true`, and `YARAX_FORGE_UPDATE_INTERVAL=24:00:00` in `.env`, then run `docker compose -f compose.entra.yaml up -d --force-recreate clamd yarax`.
4. **Central caches shared across repositories and stacks:**
   - **Central host folders (simplest):** point `.env` in every repo to shared host folders outside the repository (`CLAMAV_SIGNATURES_SOURCE=D:/docker-cache/clamav` and `YARAX_RULES_SOURCE=D:/docker-cache/yarax-rules`; on Linux run `sudo chown -R 1654:1654 <yarax-cache-dir>`).
   - **External Docker volumes or team LAN mirrors:** see [Scanner Signature Caching & Central Caches](docs/local-docker-entra.md#4-scanner-signature-caching-offline-mode-and-central-caches) for full copy, external-volume, and `cvdupdate` mirror instructions.

---

## Choose a storage target

Local disk storage (`DirectoryUploadStorage` / `DirectoryDownloadStorage`) is built into `AdaskoTheBeAsT.FileTransfer` + `.DependencyInjection` via `AddDirectoryTarget`, `AddDirectoryUploadTarget`, and `AddDirectoryDownloadTarget`.

All 16 cloud, drive, protocol, and artifact-registry storage providers live in the standalone Layer 0 **`AdaskoTheBeAsT.Storage.*`** NuGet packages (`AdaskoTheBeAsT.Storage.Abstractions` + one package per backend) so your app pulls in only the SDKs it uses. Register any Layer 0 store on `IServiceCollection` with its `AddStorage*` extension, then bridge it into `AddFileTransfer(...)` through `StorageBridgeBuilderExtensions` (`StorageUploadAdapter` / `StorageDownloadAdapter`, preserving optional capabilities such as `IServerSideCopyStorage`, `IObjectTagStorage`, and `IPresignedUploadStorage` via `IStorageCapabilityProvider`):

- **`AddNamedStorageTarget("target", storeName?, enableUpload, enableDownload)`** — bridges a store registered in `IStorageStoreResolver` for uploads, downloads, or both.
- **`AddStorageTarget("target", storeOrFactory)`** — registers a bidirectional Layer 0 store (`IWriteStorage` + `IReadStorage`) directly.
- **`AddStorageWriteTarget("target", factory)`** — registers an **upload-only** (`IWriteStorage`) target, e.g. for write-only dropboxes.
- **`AddStorageReadTarget("target", factory)`** — registers a **download-only** (`IReadStorage`) target, e.g. for read-only replicas or CDN origins.

The target name passed to `MapValidatedUpload` or `MapFileDownload` is chosen by the app, not the caller. For example, use `"disk"` for one route, `"archive"` for SharePoint, and `"partner-ftps"` for B2B deliveries.

```mermaid
flowchart TD
    Need{"🧭 Where do your files live?"}
    Need -->|"💾 Local / Mounted Volume<br/>(Disk · NFS · EFS · FSx · Filestore)"| Dir["📁 Built-in Directory*Storage<br/>or AdaskoTheBeAsT.Storage.FileSystem"]
    Need -->|"☁️ Cloud Object Storage"| Obj["🪣 Azure Blob · AWS S3 / R2 / MinIO · GCS"]
    Need -->|"📂 Cloud Drives & Docs"| Drive["🗂️ SharePoint · OneDrive · Google Drive · Dropbox · Box"]
    Need -->|"🔌 File Transfer Protocols"| Proto["🔐 SFTP (SSH) · FTPS / FTP · WebDAV (HTTPS)"]
    Need -->|"🏢 Corporate File Shares<br/>(No OS Mount Needed)"| Share["🖥️ SMB2 / SMB3 (Direct) · Azure Files (REST)"]
    Need -->|"📦 Artifact & Package Registries"| Reg["🐸 JFrog Artifactory · NuGet v3 Feeds"]
    Need -->|"🔀 High Availability / Multi-Store"| Multi["⚡ CompositeUploadStorage + CompositeDownloadStorage<br/>(Parallel Fan-Out · Rollback · Failover)"]
```

### Storage target comparison

| Target | Package | Layer 0 DI / FileTransfer bridge | No-overwrite upload guard | Streaming download capabilities |
| --- | --- | --- | --- | --- |
| 💾 Local / mounted directory | Built into `AdaskoTheBeAsT.FileTransfer` (or `AdaskoTheBeAsT.Storage.FileSystem`) | `AddDirectory*("disk", dir)` or `AddStorageFileSystem` + `AddNamedStorageTarget` | `.partial` + `File.Move(..., overwrite: false)` | Seekable `FileStream`, byte ranges, deterministic ETag |
| ☁️ Azure Blob Storage | `AdaskoTheBeAsT.Storage.AzureBlob` | `AddStorageAzureBlob` + `AddNamedStorageTarget` | `If-None-Match: *` | Native streaming download, `HttpRange`, ETag `If-Match`, presigned + server-side copy |
| ☁️ S3 / S3-compatible | `AdaskoTheBeAsT.Storage.AwsS3` | `AddStorageAwsS3` + `AddNamedStorageTarget` | `IfNoneMatch: *` | Native `GetObjectAsync`, `ByteRange`, ETag `If-Match`, presigned + server-side copy |
| ☁️ Google Cloud Storage | `AdaskoTheBeAsT.Storage.GoogleCloud` | `AddStorageGoogleCloud` + `AddNamedStorageTarget` | `ifGenerationMatch=0` | Backpressure-bounded `Pipe`, byte ranges, generation `If-Match`, presigned + server-side copy |
| 📂 SharePoint | `AdaskoTheBeAsT.Storage.SharePoint` | `AddStorageSharePoint` + `AddNamedStorageTarget` | `conflictBehavior: fail` | Graph streaming download, byte ranges, ETag, no auth on 302 |
| 📂 Microsoft OneDrive | `AdaskoTheBeAsT.Storage.OneDrive` | `AddStorageOneDrive` + `AddNamedStorageTarget` | `conflictBehavior: fail` | Graph streaming download, byte ranges, ETag, no auth on 302 |
| 📂 Google Drive | `AdaskoTheBeAsT.Storage.GoogleDrive` | `AddStorageGoogleDrive` + `AddNamedStorageTarget` | Pre-generated file ID | `alt=media&supportsAllDrives=true`, byte ranges, ETag |
| 📂 Dropbox | `AdaskoTheBeAsT.Storage.Dropbox` | `AddStorageDropbox` + `AddNamedStorageTarget` | `mode: add`, `strict_conflict: true` | `POST /2/files/download`, `Dropbox-API-Result`, rev `If-Match`, ranges |
| 📂 Box | `AdaskoTheBeAsT.Storage.Box` | `AddStorageBox` + `AddNamedStorageTarget` | `409 item_name_in_use` + SHA-1 digests | Handles `202 Retry-After`, follows 302 without auth leak, byte ranges |
| 🔌 SFTP | `AdaskoTheBeAsT.Storage.Sftp` | `AddStorageSftp` + `AddNamedStorageTarget` | `.partial` + `SSH_FXP_RENAME` | Pinned SHA-256 host key, direct seek + bounded range stream |
| 🔌 FTPS / FTP | `AdaskoTheBeAsT.Storage.Ftp` | `AddStorageFtp` + `AddNamedStorageTarget` | `.partial` + non-overwriting move | Explicit TLS + cert pin, `REST` offset resume + bounded range stream |
| 🔌 WebDAV (RFC 4918) | `AdaskoTheBeAsT.Storage.WebDav` | `AddStorageWebDav` + `AddNamedStorageTarget` | `.partial` + `MOVE` (`Overwrite: F`) | HTTPS `GET` streaming, `Range`, `If-Match` / `ETag` |
| 🏢 SMB2 / SMB3 (direct) | `AdaskoTheBeAsT.Storage.Smb` | `AddStorageSmb` + `AddNamedStorageTarget` | `FILE_CREATE` `.partial` + `ReplaceIfExists=false` | Direct SMB2/3 chunked `ReadFile` stream, byte ranges, no OS mount |
| 🏢 Azure Files | `AdaskoTheBeAsT.Storage.AzureFiles` | `AddStorageAzureFiles` + `AddNamedStorageTarget` | `.partial` + rename `replace-if-exists: false` | Azure Files REST streaming, `x-ms-range`, ETag `If-Match` |
| 📦 JFrog Artifactory | `AdaskoTheBeAsT.Storage.Artifactory` | `AddStorageArtifactory` + `AddNamedStorageTarget` | `HEAD` create-only guard + `X-Checksum-Sha256` | HTTPS `GET` streaming, `Range`, `If-Match` / `ETag` / SHA-256 |
| 📦 NuGet v3 feed | `AdaskoTheBeAsT.Storage.NuGet` | `AddStorageNuGet` + `AddNamedStorageTarget` | NuGet feed `409 Conflict` (`NativeNupkg` or `WrapContent`) | `PackageBaseAddress/3.0.0` streaming, `Range`, `If-Match`, optional unwrap |

### Combine named sources, pipelines, and targets in one app

To send PDFs to SharePoint while leaving the local-disk routes unchanged, install `AdaskoTheBeAsT.Storage.SharePoint`, register the store on `builder.Services`, and bridge it inside `AddFileTransfer(...)` (assuming an `ISharePointStorageClient` and a `"write-archive"` authorization policy are registered):

```csharp
using AdaskoTheBeAsT.Storage.SharePoint;

builder.Services.AddStorageSharePoint(
    sp => sp.GetRequiredService<ISharePointStorageClient>(),
    o =>
    {
        o.StoreName = "archive";
        o.Folder = "Incoming";
    });

builder.Services.AddFileTransfer(ft => ft
    .AddPipeline("archive-pdfs", p => p
        .UseStaging("shared")
        .AllowMimeTypes("application/pdf")
        .UseLibmagicMimeDetector()
        .UseFileScanEngine(new FileScanEngineUploadScannerOptions
        {
            MaximumFileBytes = 10L * 1024 * 1024,
        }))
    .AddNamedStorageTarget("archive"));
```

After `builder.Build()`, map the route reusing the `"stream"` source from the quick start:

```csharp
app.MapValidatedUpload("/uploads/archive", new UploadEndpointOptions
{
    SourceName = "stream",
    PipelineName = "archive-pdfs",
    TargetName = "archive",
    AuthorizationPolicy = "write-archive",
});
```

### More storage registration examples

#### 🌐 WebDAV (Nextcloud, ownCloud, Synology/QNAP NAS, Apache `mod_dav`)

```csharp
using AdaskoTheBeAsT.Storage.WebDav;

builder.Services.AddStorageWebDav(new WebDavStorageOptions
{
    StoreName = "nextcloud",
    BaseUri = new Uri("https://cloud.example.com/remote.php/dav/files/uploader/"),
    Directory = "incoming",
    EnsureDirectoryExists = true,
    AuthenticateAsync = WebDavAuthentication.Basic(username, appPassword),
});

builder.Services.AddFileTransfer(ft => ft.AddNamedStorageTarget("nextcloud"));
```

#### 🔒 FTPS (Explicit TLS by default, optional SHA-256 certificate pinning)

```csharp
using AdaskoTheBeAsT.Storage.Ftp;

builder.Services.AddStorageFtp(new FtpStorageOptions
{
    StoreName = "partner-ftps",
    Host = "ftps.partner.example",
    Port = 21,
    Username = ftpUser,
    Password = ftpPassword,
    Directory = "/incoming",
    CertificateSha256 = "SHA256:...", // Optional pin; omit to use OS PKI validation
});

builder.Services.AddFileTransfer(ft => ft.AddNamedStorageTarget("partner-ftps"));
```

#### 🖥️ Direct SMB2 / SMB3 (Windows shares & NAS from Linux containers without OS mounts)

```csharp
using AdaskoTheBeAsT.Storage.Smb;

builder.Services.AddStorageSmb(new SmbStorageOptions
{
    StoreName = "nas-smb",
    Host = "fileserver.corp.local",
    ShareName = "uploads",
    Directory = "incoming",
    Domain = "CORP",
    Username = smbUser,
    Password = smbPassword,
    EnsureDirectoryExists = true,
});

builder.Services.AddFileTransfer(ft => ft.AddNamedStorageTarget("nas-smb"));
```

#### 📦 Box (Direct multipart < 20 MiB + SHA-1 chunked upload sessions >= 20 MiB)

```csharp
using AdaskoTheBeAsT.Storage.Box;

builder.Services.AddStorageBox(new BoxStorageOptions
{
    StoreName = "box",
    FolderId = "123456789",
    AccessTokenProvider = getBoxAccessToken,
});

builder.Services.AddFileTransfer(ft => ft.AddNamedStorageTarget("box"));
```

#### ☁️ Microsoft OneDrive (Standalone package for Personal & Business via Microsoft Graph)

```csharp
using AdaskoTheBeAsT.Storage.OneDrive;
using Azure.Identity;

builder.Services.AddStorageOneDrive(
    _ => new DefaultAzureCredential(),
    o =>
    {
        o.StoreName = "onedrive";
        o.Target = OneDriveDriveTarget.User("alice@contoso.com"); // Or .Me() / .Drive(driveId)
        o.Folder = "Incoming";
    });

builder.Services.AddFileTransfer(ft => ft.AddNamedStorageTarget("onedrive"));
```

#### 📦 JFrog Artifactory & NuGet v3 feed (and parallel multi-storage with failover download)

```csharp
using AdaskoTheBeAsT.Storage.Artifactory;
using AdaskoTheBeAsT.Storage.NuGet;

builder.Services.AddStorageArtifactory(new ArtifactoryStorageOptions
{
    StoreName = "jfrog",
    BaseUri = new Uri("https://company.jfrog.io/artifactory/"),
    Repository = "uploads-generic-local",
    Prefix = "incoming",
    AuthenticateAsync = ArtifactoryAuthentication.AccessToken(jfrogToken),
});

builder.Services.AddStorageNuGet(new NuGetStorageOptions
{
    StoreName = "nuget-mirror",
    ServiceIndexUri = new Uri("https://packages.example.com/v3/index.json"),
    PackageMode = NuGetPackageMode.WrapContent, // Or NuGetPackageMode.NativeNupkg (default)
    AuthenticateAsync = NuGetAuthentication.ApiKey(nugetApiKey),
});

builder.Services.AddFileTransfer(ft => ft
    .AddNamedStorageTarget("jfrog")
    .AddNamedStorageTarget("nuget-mirror")
    // Register a parallel composite target:
    // - UseUploadOnly() / AddCompositeUploadTarget(...) for upload-only fan-out
    // - EnableFailoverDownload() (default on AddCompositeTarget) for upload + failover download
    // - Write policies: UseAllMustSucceed(), UsePrimaryRequired(), or UseQuorum(minSucceeded)
    .AddCompositeTarget("multi-ha", c => c
        .AddTarget("jfrog", isPrimary: true)
        .AddTarget("nuget-mirror")
        .UseParallelExecution()
        .UseWritePolicy(UploadStorageWritePolicy.AllMustSucceed)
        .ConfigureDownloadFailover(f => f.FailoverOn(DownloadError.Unavailable, DownloadError.NotFound))));
```

Composite uploads report both **per-store progress** (`IUploadStorageProgress` / SignalR `UploadStorageTargetProgress`) and the **aggregated average** across all targets on `UploadProgress` / `UploadFileProgress`, and preserve per-target `StorageReceipt.Targets` entries for compensating rollback and cross-provider failover downloads.

Use distinct names for registrations of the same kind. When multiple pipelines call `.UseStaging("shared")`, they share one `UploadStaging` admission budget. Non-web hosts can resolve `UploadPipeline` with `GetRequiredKeyedService<UploadPipeline>(name)` and `IUploadStorage` with `GetRequiredKeyedService<IUploadStorage>(name)` without referencing ASP.NET Core.

Use a private container/bucket and a credential with least-privilege data-plane permissions. For SharePoint, the target folder must already exist and you supply the Microsoft Graph **drive ID**, not the site ID. Neither `AdaskoTheBeAsT.FileTransfer` nor any `AdaskoTheBeAsT.Storage.*` package depends on native `libmagic`. For a custom destination outside `AdaskoTheBeAsT.Storage.*`, implement `IUploadStorage` (or `IWriteStorage` / `IReadStorage`) and register it with `AddTarget<T>("name")` or `AddStorageTarget(...)`: write from the validated stream, return a receipt only after confirmation, and use the receipt to roll back.

The [provider notes](docs/storage-providers.md) explain setup, conditional writes, rollback differences, and how to verify AWS S3, R2, and MinIO independently.

---

## Streaming downloads

Every storage backend implements `IDownloadStorage` (`OpenReadAsync`) so files stream directly from storage to the HTTP response, gRPC server stream, or application consumer with **zero full-file buffering**.

```mermaid
flowchart LR
    subgraph Clients["🧑‍💻 Download Clients"]
        direction TB
        C1["🌐 HTTP GET / HEAD<br/>(Range · If-None-Match · If-Match · If-Range)"]
        C2["⚡ gRPC Server Stream<br/>(FileTransferUpload.Download)"]
        C3["🧩 Direct Code<br/>(IDownloadStorage.OpenReadAsync)"]
    end

    subgraph Guard["🔐 Auth, Ownership & Headers"]
        direction TB
        Auth["🛡️ Authorization Policy<br/>+ NameIdentifier"]
        Resolve["🔎 App Ownership Lookup<br/>(ResolveFileAsync — Prevents IDOR)"]
        Cond{"🏷️ Conditional / Range<br/>Check (RFC 9110)"}
        Headers["🔒 Security Headers<br/>nosniff · attachment · no-store · ETag"]
        Auth --> Resolve --> Cond --> Headers
    end

    subgraph Backends["🗄️ 16 IDownloadStorage Backends (+ Failover Composite)"]
        direction TB
        B1["💾 Local Disk"]
        B2["☁️ Azure Blob · S3 · GCS"]
        B3["📂 SharePoint · OneDrive · GDrive · Dropbox · Box"]
        B4["🔌 SFTP · FTPS · WebDAV · SMB2/3 · Azure Files"]
        B5["📦 JFrog Artifactory · NuGet v3 · Composite Failover"]
    end

    C1 --> Auth
    C2 --> Auth
    Headers -->|"🌊 Zero-Buffer Stream (200 / 206)"| B1 & B2 & B3 & B4 & B5
    C3 -->|"📥 OpenReadAsync"| B1 & B2 & B3 & B4 & B5
    Cond -.->|"♻️ 304 Not Modified<br/>⚠️ 412 / 416"| C1
```

### 🌐 ASP.NET Core streaming download endpoint (`MapFileDownload`)

Register an upload/download target (with `AddDirectory*Target`, `AddNamedStorageTarget`, or `AddStorageReadTarget`) and map a `GET`/`HEAD` route using `MapFileDownload`. Always supply `ResolveFileAsync` to enforce per-user or per-tenant ownership before touching storage (preventing IDOR):

```csharp
using System.Security.Claims;
using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.Storage.AzureBlob;
using Azure.Identity;

builder.Services.AddAuthorizationBuilder()
    .AddPolicy("read-uploads", policy => policy.RequireClaim("permission", "files.read"));

builder.Services.AddStorageAzureBlob(o =>
{
    o.StoreName = "ingest";
    o.ServiceUri = "https://myaccount.blob.core.windows.net";
    o.ContainerName = "ingest";
    o.Prefix = "incoming/";
    o.Credential = new DefaultAzureCredential();
});
builder.Services.AddStorageAzureBlob(o =>
{
    o.StoreName = "archive-read";
    o.ServiceUri = "https://myreplica.blob.core.windows.net";
    o.ContainerName = "archive";
    o.Prefix = "incoming/";
    o.Credential = new DefaultAzureCredential();
});

// Bridge write-only and read-only targets independently:
builder.Services.AddFileTransfer(ft => ft
    .AddAspNetCoreEndpoints()
    .AddNamedStorageTarget("ingest", enableUpload: true, enableDownload: false)
    .AddNamedStorageTarget("archive-read", enableUpload: false, enableDownload: true));

app.MapFileDownload("/files/{id}", new DownloadEndpointOptions
{
    TargetName = "archive-read",
    AuthorizationPolicy = "read-uploads",
    ResolveFileAsync = async (httpContext, routeId, ct) =>
    {
        var userId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var record = await fileRepository.FindAsync(routeId, ct);
        if (record is null)
        {
            return DownloadResolution.NotFound();
        }

        if (!string.Equals(record.OwnerId, userId, StringComparison.Ordinal))
        {
            return DownloadResolution.Forbid();
        }

        return DownloadResolution.Allow(
            id: record.StorageId,
            fileName: record.OriginalFileName,
            contentType: record.DetectedMimeType);
    },
});
```

Every `MapFileDownload` response automatically emits hardened defaults:

- **`X-Content-Type-Options: nosniff`** to prevent MIME-sniffing XSS.
- **`Content-Disposition: attachment`** with header-sanitized ASCII + RFC 5987 `filename*` encoding by default (opt into `inline: true` only for vetted content types).
- **`Cache-Control: private, no-store`** by default so shared proxies never cache private files.
- **Full RFC 9110 conditional & partial download support** (`ETag`, `Last-Modified`, `Accept-Ranges: bytes`, `If-None-Match` -> `304`, `If-Match` -> `412`, single byte `Range` -> `206`, `If-Range` mismatch -> fallback `200`, unsatisfiable range -> `416` with `Content-Range: bytes */N`, and `HEAD` without streaming the body).

| HTTP status | Meaning |
| --- | --- |
| `200 OK` | Full file streamed directly from storage (or `HEAD` metadata only) |
| `206 Partial Content` | Satisfied single byte-range request with `Content-Range: bytes from-to/total` |
| `304 Not Modified` | Client `If-None-Match` matched the stored `ETag` (no bytes transferred) |
| `401` / `403` | Unauthenticated or rejected by authorization policy / `DownloadResolution.Forbid()` |
| `404 Not Found` | Unknown route ID or missing object in storage (`DownloadError.NotFound`) |
| `412 Precondition Failed` | `If-Match` precondition did not match current storage ETag / revision / generation |
| `416 Range Not Satisfiable` | Byte range falls outside the file size (`Content-Range: bytes */total`) |

Custom minimal APIs and MVC controllers can also inject `IHttpDownloadExecutor` directly without `MapFileDownload`. In tests, override download targets independently with `ReplaceDownloadTarget(...)`.

### ⚡ gRPC streaming downloads (`Source.Grpc`)

The built-in `FileTransferUpload.Download` RPC streams a first `DownloadChunkResponse` containing `metadata` (`length`, `content_type`, `version`, `supports_range`, and optional `content_range`) followed by 64 KiB `data` frames. Domain errors map to standard gRPC status codes (`NotFound`, `FailedPrecondition`, `OutOfRange`, `InvalidArgument`, `Unimplemented`) with a `download-error` response trailer:

```csharp
using AdaskoTheBeAsT.FileTransfer.Source.Grpc.V1;

using var call = grpcClient.Download(new DownloadFileRequest
{
    StorageId = receipt.Id,
    HasRange = true,
    RangeFrom = 0,
    HasRangeTo = true,
    RangeTo = 65_535,
    IfMatch = receipt.Version ?? string.Empty,
});

await foreach (var frame in call.ResponseStream.ReadAllAsync(cancellationToken))
{
    if (frame.PayloadCase == DownloadChunkResponse.PayloadOneofCase.Metadata)
    {
        Console.WriteLine($"Streaming {frame.Metadata.Length} bytes ({frame.Metadata.Version})");
    }
    else if (frame.PayloadCase == DownloadChunkResponse.PayloadOneofCase.Data)
    {
        await outputStream.WriteAsync(frame.Data.Memory, cancellationToken);
    }
}
```

### 🧩 Direct programmatic downloads (`IDownloadStorage`)

Non-web workers and background services can resolve `IDownloadStorage` directly from DI and stream bytes with optional range, ETag check, and `IProgress<long>`:

```csharp
var storage = serviceProvider.GetRequiredKeyedService<IDownloadStorage>("disk");

// Stream directly to a destination with progress reporting:
var metadata = await storage.DownloadToAsync(
    new DownloadRequest(receipt.Id, new DownloadRange(0, 1024 * 1024 - 1), receipt.Version),
    destinationStream,
    progress,
    cancellationToken);

// Or open the live stream directly for custom consumers:
await using var result = await storage.OpenReadAsync(
    receipt,
    range: new DownloadRange(0, 1024 * 1024 - 1),
    matchVersion: true,
    cancellationToken: cancellationToken);

await result.Content.CopyToAsync(destinationStream, cancellationToken);
```

---

## Follow live progress (SSE & SignalR)

Install **`AdaskoTheBeAsT.FileTransfer.Notification.Sse`**, **`AdaskoTheBeAsT.FileTransfer.Notification.SignalR`**, both simultaneously, or neither (zero transports yields `NullUploadProgress.Instance`). Both transports emit the exact same single-object JSON wire payloads (`UploadProgressEvent`, `UploadFileProgressEvent`, `UploadStorageTargetProgressEvent`) under canonical event names `UploadProgress`, `UploadFileProgress`, and `UploadStorageTargetProgress` ([ADR 0021](docs/adr/0021-pluggable-notification-transports-signalr-and-sse.md)).

Connect with the same authenticated identity (`ClaimTypes.NameIdentifier`) as the upload request and correlate by the UUID you send in `X-Upload-Id` (and optionally `?operationId={guid}` on `/events/uploads`).

| Stage | What to display |
| --- | --- |
| 📥 `Receiving` | Progress from 0% to 100%. With a streaming manifest this counts file bytes; otherwise it counts request-body bytes, including framing and fields. If neither a manifest nor `Content-Length` is available, show an indeterminate bar until reception finishes at 100%. |
| 🔬 `CheckingMime` | Checking the actual MIME type for the current file. |
| 🦠 `Scanning` | Waiting for the malware scan (`Scanner.FileScan`) verdict for the current file. |
| 🚀 `Storing` | Percentage of file bytes transferred to the final destination across the whole batch. 100% means the destination has confirmed every write. |
| ✅ `Completed`, 🚫 `Rejected`, 💥 `Failed`, 🛑 `Canceled` | Terminal status. Use the HTTP response to determine the result. |

`percentage` is a whole number or `null`. MIME detection and malware scanning report the current step, not a percentage. `fileNumber` is one-based for checks and final storage. Small or fast transfers can jump straight from 0% to 100%.

### Progress stage lifecycle

```mermaid
stateDiagram-v2
    state "📥 Receiving (0..100%)" as Receiving
    state "🔬 CheckingMime" as CheckingMime
    state "🦠 Scanning (FileScan)" as Scanning
    state "🚀 Storing (0..100%)" as Storing
    state "✅ Completed" as Completed
    state "🚫 Rejected" as Rejected
    state "💥 Failed" as Failed
    state "🛑 Canceled" as Canceled

    [*] --> Receiving
    Receiving --> CheckingMime: 📦 All bytes staged
    Receiving --> Rejected: 📏 Limit / manifest violation
    Receiving --> Canceled: 🔌 Client disconnected
    CheckingMime --> Scanning: ✅ MIME allowed
    CheckingMime --> Rejected: 🎭 Spoofed / disallowed MIME
    Scanning --> CheckingMime: 🔁 Clean (next file)
    Scanning --> Storing: 🛡️ All files clean
    Scanning --> Rejected: ☠️ Malware / scan incomplete
    Storing --> Completed: 🧾 Every target write confirmed
    Storing --> Failed: ↩️ Target error (rollback triggered)
    Storing --> Canceled: 🛑 Request canceled
    Completed --> [*]
    Rejected --> [*]
    Failed --> [*]
    Canceled --> [*]
```

### Real-time notification flow (SSE / SignalR / Custom)

```mermaid
sequenceDiagram
    participant C as 🧑‍💻 Client
    participant A as 🚪 Upload Endpoint
    participant P as 🛡️ Shared Pipeline
    participant N as 📡 SSE / SignalR Transport
    participant S as 🗄️ Storage Target

    C->>N: 🔐 Connect (/events/uploads or /hubs/uploads)
    C->>A: 📤 POST upload with X-Upload-Id
    A->>P: 📦 Begin staged batch
    P-->>N: 📥 UploadProgress (Receiving 0..100%)
    N-->>C: 📊 Live reception progress
    P-->>N: 🔬 CheckingMime & 🦠 Scanning per file
    N-->>C: 🔍 Validation stage updates

    alt ✅ Every file passes MIME & malware scan
        P->>S: 🚀 Stream verified files
        P-->>N: 🚀 UploadProgress / UploadStorageTargetProgress
        N-->>C: 📈 Storage transfer progress
        S-->>P: 🧾 StorageReceipts
        P-->>N: ✅ UploadProgress (Completed)
        N-->>C: 🎉 Done for operationId
        P-->>A: 📦 Files, receipts, and fields
        A-->>C: ✅ 200 OK JSON
    else 🚫 Rejected, 💥 Failed, or 🛑 Canceled
        P-->>N: 🚨 Terminal stage (Rejected / Failed / Canceled)
        N-->>C: 🔔 Best-effort terminal update
        P-->>A: 🧹 Clean staging & surface error
        A-->>C: 🚫 413 / 415 / 422 / 503 response
    end
```

```typescript
import { createSseProgressTransport, upload } from "@adaskothebeast/upload-client";
// Optional: import { createSignalRProgressTransport } from "@adaskothebeast/upload-client/signalr";

export async function uploadWithLiveProgress(file: File, getAccessToken: () => Promise<string>, onProgress: (p: unknown) => void) {
    // Zero-dependency SSE: cookie auth uses EventSource; Bearer auth uses fetch() streaming (no token in query string).
    const progress = createSseProgressTransport("/events/uploads", getAccessToken);
    // Or swap in SignalR with one line:
    // const progress = createSignalRProgressTransport("/hubs/uploads", getAccessToken);

    const controller = new AbortController();
    return await upload(
        { endpoint: "/uploads/stream", progress, accessToken: getAccessToken },
        "multipart",
        [file],
        onProgress,
        controller.signal,
    );
}
```

Events are best effort and aren't replayed. If you implement a custom `IUploadStorage`, override the `StoreAsync` overload with `IProgress<long>` to report intermediate bytes for the current file. Without it, storage progress advances when each file is confirmed.

For SSE, apply `.DisableRequestTimeout()` (response headers automatically include `X-Accel-Buffering: no` and periodic `Heartbeat` keepalives), enforce `SseUploadNotificationOptions` connection caps (`429`), and prefer HTTP/2 or HTTP/3. For SignalR browser WebSockets, configure JWT bearer authentication to accept `access_token` **only on the hub route** over HTTPS and avoid logging that query value. Both transports require a unique `ClaimTypes.NameIdentifier` across accepted issuers and tenants; configure backplane scale-out (Redis/Azure SignalR for SignalR, or custom `IUploadProgressStreamPublisher`/`IUploadProgressStreamSubscriber` for SSE) when notifications and uploads land on different replicas.

---

## Deployment checklist

- **Private scanner.** Run `clamd` as a separate service or sidecar on loopback or a restricted service network. In production, don't publish port `3310`. Its TCP listener has no native authentication or encryption. Keep signatures current and protect traffic that crosses a trust boundary.
- **Verified scan limits.** Align `StreamMaxLength`, `MaxFileSize`, and `MaxScanSize`. Enable `AlertExceedsMax` and `AlertEncrypted` to surface supported inspection limits and encrypted content. Reject unverified formats if your policy requires full inspection. A clean verdict isn't proof that a file is harmless.
- **2 GiB is the upload ceiling, not a promise from ClamAV.** ClamAV documents an approximately 2 GB single-file engine ceiling. Use a lower verified scanner cap unless your deployed engine and configuration can scan exactly **2,147,483,648 bytes**. Don't substitute independent chunk scans for a full-file scan.
- **Private staging.** Give each app process its own application-owned staging directory outside the web root. Budget for staging, buffered ASP.NET Core temp files, and ClamAV's temporary storage. Schedule `UploadStaging.RemoveAbandonedWorkspaces` to remove stale workspaces after crashes.
- **Authorization and ingress.** Require an appropriate policy for each configured target. If using cookies, provide CSRF protection that validates a header without parsing the form. Align server and proxy size limits and timeouts. For a failed or interrupted request, handle retries in your app; the standard upload endpoint is not resumable (use `Source.Tus` when resumability is required).
- **Multi-pod async jobs & webhooks.** Replace the default `InMemoryUploadJobStore` with `AdaskoTheBeAsT.FileTransfer.JobStore.Dapper` across horizontally scaled instances. Configure strong HMAC-SHA256 signing secrets on `MapFileScanVerdictWebhook` (`X-Messaging-Timestamp` + `X-Messaging-Signature-256` with replay-window enforcement) and dead-letter queues on Layer 0 `AdaskoTheBeAsT.Messaging.*` consumers.

When using `AdaskoTheBeAsT.FileScan.Engine.ClamAV` (backed by `AdaskoTheBeAsT.ClamAV.Client`), ClamAV scanning uses [ClamAV's documented `zINSTREAM` / `:ro` `zSCAN` protocol](https://docs.clamav.net/manual/Usage/ClamdProtocol.html#instream) with bounded replies, 64-bit byte counts, and a cancellable deadline. [ADR 0001](docs/adr/0001-upload-pipeline.md) and [ADR 0019](docs/adr/0019-consolidate-malware-scanners-on-filescan.md) explain the protocol and Layer 2 consolidation decisions.

---

## Build and test

Use the .NET 11 SDK and both ASP.NET Core runtimes (`net10.0` + `net11.0`). The `.Detector.Libmagic` package and its tests use native `libmagic`. Check the [runtime requirements](https://www.nuget.org/packages/Mime) for your platform.

```powershell
dotnet test -c Release
dotnet pack -c Release -o artifacts
```

When sibling checkouts (`..\AdaskoTheBeAsT.Storage`, `..\AdaskoTheBeAsT.Messaging`, `..\AdaskoTheBeAsT.FileScan`) exist beside this repo, `Directory.Build.props` automatically uses local `ProjectReference`s; pass `-p:UseLocalStorageProjects=false -p:UseLocalMessagingProjects=false -p:UseLocalFileScanProjects=false` to build and pack strictly against published NuGet.org packages. Run `.\format.ps1` to apply Roslyn formatting and ReSharper cleanup.

```mermaid
flowchart LR
    Suite["🧪 Solution & Test Pyramid<br/>(37 Projects · 21 Test Suites · net10.0 + net11.0)"]
    Suite -->|"⚡ Milliseconds"| Unit["🧩 15 Unit Test Suites<br/>1 per shipping library (policy, DI, AsyncScan, Dapper, Notification.*, detectors, scanner, sources)"]
    Suite -->|"🌐 Real Kestrel"| Kestrel["🚀 5 Full-Stack Suites<br/>AspNetCore (SSE + SignalR) · UploadApi OWASP · Tus · gRPC · GraphQL"]
    Suite -->|"🐳 Live Docker + WireMock"| Scanner["📦 1 Scanner Integration Suite<br/>ClamAV · YARA-X · CompositeScanEngine · FileScan HTTP WireMock"]
```

- **Solution layout (`AdaskoTheBeAsT.FileTransfer.slnx`, 37 projects total):** 15 shipping library projects in `src/`, 1 hardened sample API in `samples/UploadApi/`, **15** unit test projects in `test/unit/`, and **6** integration test projects in `test/integ/`.
- **`test/unit/` (15 projects):** one `.Test` project per shipping library (`FileTransfer`, `DependencyInjection`, `AspNetCore`, `AsyncScan`, `JobStore.Dapper`, `Notification.SignalR`, `Notification.Sse`, `Detector.FileSignatures`, `Detector.Libmagic`, `Detector.ManagedCodeMimeTypes`, `Scanner.FileScan`, `Source.Grpc`, `Source.HotChocolate`, `Source.Multipart`, `Source.Tus`). Each project multi-targets `net10.0` and `net11.0`.
- **`test/integ/` (6 projects):**
  - **ASP.NET Core, sample OWASP security & full-stack sources (real Kestrel + `Detector.Libmagic`):** [ASP.NET Core endpoint, Alba + Reqnroll, SignalR, and Mode 2A/2B/3 checks](test/integ/AdaskoTheBeAsT.FileTransfer.AspNetCore.IntegrationTest/UploadPolicy.feature), `UploadApi.IntegrationTest` (OWASP security headers, HSTS/`__Host-` cookies, `AllowedHosts`, rate limiting, `X-Correlation-ID`, sanitized RFC 9457 fallback errors, health probes), `Source.Tus.IntegrationTest` (HTTP/1.1 resumable uploads + SHA-256 checksums), `Source.Grpc.IntegrationTest` (HTTP/2 streaming + progress), and `Source.HotChocolate.IntegrationTest` (GraphQL multipart uploads + error mapping).
  - **Testcontainers + WireMock (`Scanner.FileScan.IntegrationTest`):** exercises `clamav/clamav:1.4`, `adaskothebeast/yarax-webapi:chiseled`, `CompositeScanEngine`, and `FileScan.WebApi` WireMock.Net HTTP wire contracts (auto-skipped when Linux Docker containers are unavailable; set `FILETRANSFER_SKIP_DOCKER_TESTS=1` to force-skip).
  - **Companion repository test suites:** Storage provider Testcontainers & WireMock suites (Azurite, MinIO, FakeGCS, SFTP, FTPS, Samba, WebDAV, Azure Files, SharePoint, OneDrive, Google Drive, Dropbox, Box, Artifactory, NuGet) live in `AdaskoTheBeAsT.Storage`; broker suites live in `AdaskoTheBeAsT.Messaging`; scan engine/worker suites live in `AdaskoTheBeAsT.FileScan`.
- **Opt-in live ClamAV:** wait until your local scanner is ready, set `UPLOADS_CLAMD_TEST_PORT` to its port, and rerun `dotnet test -c Release`.
- **Opt-in 2 GiB boundary:** run the command below to exercise exactly 2 GiB and one byte over through Kestrel. It uses a test scanner and target, so it doesn't verify ClamAV's large-file capability. Allow 2 GiB of staging space per concurrently tested target.

```powershell
$env:UPLOADS_LARGE_TESTS = "1"
dotnet test --project test/integ/AdaskoTheBeAsT.FileTransfer.AspNetCore.IntegrationTest/AdaskoTheBeAsT.FileTransfer.AspNetCore.IntegrationTest.csproj -c Release -- --filter-trait 'Category=LargeUpload'
```

Normal builds treat warnings as errors. To review FileTransfer against the extended analyzer ruleset without failing the build on existing findings, run `dotnet build -p:UseInteropAnalyzers=true -p:TreatWarningsAsErrors=false`.

---

## Upgrading from v1.x to v2.0.0

Version `2.0.0` removes hidden SignalR coupling from `AdaskoTheBeAsT.FileTransfer.AspNetCore` and introduces pluggable `Notification.*` transport packages ([ADR 0021](docs/adr/0021-pluggable-notification-transports-signalr-and-sse.md)):

| v1.x | v2.0.0 |
| --- | --- |
| SignalR bundled in `AdaskoTheBeAsT.FileTransfer.AspNetCore` | Install `AdaskoTheBeAsT.FileTransfer.Notification.SignalR` and/or `AdaskoTheBeAsT.FileTransfer.Notification.Sse` (or neither for polling-only / gRPC) |
| Implicit `services.AddSignalR()` inside `AddUploadEndpoints()` | Call `.AddSignalRUploadNotifications()` and/or `.AddSseUploadNotifications()` on `IServiceCollection` or `IFileTransferBuilder` |
| `app.MapUploadProgress("/hubs/uploads")` | `app.MapSignalRUploadNotifications("/hubs/uploads")` and/or `app.MapSseUploadNotifications("/events/uploads", policy)` |
| SignalR events `UploadProgressDetailed(id, stage, fileNumber, bytes, totalBytes, percentage)` and legacy 5-arg `UploadProgress(...)` | Single canonical JSON object payload `UploadProgress` (`UploadProgressEvent`), matching `UploadFileProgress` (`UploadFileProgressEvent`) and `UploadStorageTargetProgress` (`UploadStorageTargetProgressEvent`) across both SignalR and SSE |
| `SignalRUploadProgress` registered directly as `IUploadProgressNotifier` | Producers inject `IUploadProgressNotifier` (`CompositeUploadProgressNotifier`); transports implement `IUploadProgressTransport` and register via `AddUploadProgressTransport<T>()` |
| Frontend `UploadOptions.hubUrl: string` (hard dependency on `@microsoft/signalr`) | Optional `UploadOptions.progress?: UploadProgressTransport` with zero-dependency `createSseProgressTransport('/events/uploads')` in `@adaskothebeast/upload-client` and opt-in `createSignalRProgressTransport('/hubs/uploads')` in `@adaskothebeast/upload-client/signalr` |

---

## Package map

### Packages in this repository (15 NuGet packages)

| Package | Owns |
| --- | --- |
| `AdaskoTheBeAsT.FileTransfer` | Core upload/download contracts (`IUploadStorage`, `IDownloadStorage`), notification contracts & composite fan-out (`IUploadProgressNotifier`, `IUploadProgressTransport`, `CompositeUploadProgressNotifier`, `NullUploadProgress`, unified wire DTOs, `IUploadProgressStreamPublisher`/`Subscriber`), `StorageUploadAdapter` / `StorageDownloadAdapter` + `IStorageCapabilityProvider`, pipeline, staging, MIME policy, async job abstractions, composite storage, and local directory upload & download storage |
| `AdaskoTheBeAsT.FileTransfer.DependencyInjection` | `AddFileTransfer` fluent builder, `AddUploadProgressTransport<T>`, `StorageBridgeBuilderExtensions` (`AddNamedStorageTarget`, `AddStorageTarget`, `AddStorageWriteTarget`, `AddStorageReadTarget`), independent upload/download target registries, composite builders, and named pipeline/target wiring for web and non-web hosts |
| `AdaskoTheBeAsT.FileTransfer.AspNetCore` | `IHttpUploadSource`, `BufferedFormUploadSource`, `IHttpUploadExecutor`, `IHttpDownloadExecutor`, `MapValidatedUpload`, `MapFileDownload`, Mode 2A/3 & hybrid endpoints (`MapAsyncValidatedUpload`, `MapHybridValidatedUpload`, `MapUploadStatus`, `MapUploadCancel`, `MapDirectUploadNegotiation`, `MapDirectUploadComplete`), `UploadProcessingWorker`, and authorization (zero SignalR or SSE coupling) |
| `AdaskoTheBeAsT.FileTransfer.Notification.SignalR` | SignalR progress transport (`UploadProgressHub`, `SignalRUploadProgressTransport`, `AddSignalRUploadNotifications`, `MapSignalRUploadNotifications`) |
| `AdaskoTheBeAsT.FileTransfer.Notification.Sse` | Native .NET 10/11 Server-Sent Events progress transport (`SseUploadNotificationOptions`, `InMemoryUploadProgressStreamBroker`, `SseUploadProgressTransport`, `AddSseUploadNotifications`, `MapSseUploadNotifications`) |
| `AdaskoTheBeAsT.FileTransfer.AsyncScan` | Mode 2B/3 cloud async scanning (`MessagingAsyncScanDispatcher`, `FileScanVerdictProcessor`, `FileScanVerdictConsumerWorker`, HMAC-SHA256 `MapFileScanVerdictWebhook`, multi-engine quorum `VerdictEvaluator`, `StorageEventDirectUploadConsumerWorker`, and `MessagingUploadEventPublisher`) |
| `AdaskoTheBeAsT.FileTransfer.JobStore.Dapper` | Durable multi-pod `IUploadJobStore` backed by Dapper with atomic row-version CAS, idempotent schema bootstrap (`DapperUploadJobSchemaInitializer`), and built-in SQL dialects for SQLite, SQL Server, PostgreSQL, MySQL, and Oracle |
| `AdaskoTheBeAsT.FileTransfer.Detector.FileSignatures` | Pure-managed content-based MIME detection with `FileSignatures` (binary, archive, OOXML, and custom formats) |
| `AdaskoTheBeAsT.FileTransfer.Detector.Libmagic` | Content-based MIME detection with native `libmagic` |
| `AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes` | Zero-dependency pure-managed content-based MIME detection with `ManagedCode.MimeTypes` |
| `AdaskoTheBeAsT.FileTransfer.Scanner.FileScan` | Unified Layer 2 malware scanner adapter supporting both in-process `IScanEngine` (`ClamAV`, `YaraX`, `YaraX.Remote`, `Composite`) and remote `FileScan.WebApi` HTTP clients |
| `AdaskoTheBeAsT.FileTransfer.Source.Multipart` | Streaming `MultipartReader` upload source plugin (`StreamingMultipartUploadSource`) |
| `AdaskoTheBeAsT.FileTransfer.Source.Tus` | Native Tus 1.0.0 resumable upload source (`ITusUploadStore`, `DiskTusUploadStore`, `MapTusUpload`) |
| `AdaskoTheBeAsT.FileTransfer.Source.Grpc` | gRPC upload & streaming download service (`FileTransferGrpcService` turnkey proto + `IGrpcUploadExecutor` / `IGrpcDownloadExecutor`) |
| `AdaskoTheBeAsT.FileTransfer.Source.HotChocolate` | HotChocolate 16 GraphQL `Upload` scalar source (`IHotChocolateUploadExecutor`, `HotChocolateUploadErrorFilter`) |

### Companion ecosystem packages (separate NuGet.org repositories)

| Layer | Repository / Packages | Role |
| --- | --- | --- |
| **Layer 0 — Storage** | `AdaskoTheBeAsT.Storage.Abstractions` + 16 provider packages (`FileSystem`, `AzureBlob`, `AzureFiles`, `AwsS3`, `GoogleCloud`, `SharePoint`, `OneDrive`, `GoogleDrive`, `Dropbox`, `Box`, `Sftp`, `Ftp`, `Smb`, `WebDav`, `Artifactory`, `NuGet`) | Segregated `IReadStorage` / `IWriteStorage` backends, presigned upload URLs, server-side copy, object tags, and cloud bucket event parsers bridged via `AddNamedStorageTarget` |
| **Layer 0 — Messaging** | `AdaskoTheBeAsT.Messaging.Abstractions` + 11 broker/sink packages (`AzureServiceBus`, `AzureStorageQueue`, `AzureEventHubs`, `AwsSqs`, `AwsSns`, `AwsEventBridge`, `GoogleCloudPubSub`, `Kafka`, `RabbitMq`, `RabbitMq.Streams`, `Webhook`) | Broker-agnostic `IMessageSource` / `IMessagePublisher` & HMAC-SHA256 webhooks powering `AsyncScan` Mode 2B/3 queues and domain events |
| **Layer 2 — Malware Scanning** | `AdaskoTheBeAsT.FileScan.*` (`Contracts`, `Abstractions`, `Engine.ClamAV`, `Engine.YaraX`, `Engine.YaraX.Remote`, `Engine.Composite`, `Client.Http`, `Client.Grpc`, plus `FileScan.Worker` / `FileScan.WebApi` hosts; backed by `AdaskoTheBeAsT.ClamAV.Client` and `AdaskoTheBeAsT.YaraX.*`) | Pluggable in-process `IScanEngine` implementations, multi-engine composite fan-out, and remote HTTP/gRPC scanning consumed by `Scanner.FileScan` |

Start with `.AspNetCore`, `.DependencyInjection`, one or more `Detector.*` packages (`.Detector.Libmagic`, `.Detector.FileSignatures`, or `.Detector.ManagedCodeMimeTypes`), `.Scanner.FileScan` (paired with your chosen `AdaskoTheBeAsT.FileScan.Engine.*` package(s) or a remote `FileScan.WebApi`), and the `Source.*` packages you need; add `.AsyncScan` and `.JobStore.Dapper` for distributed async/direct uploads and multi-pod job persistence, and install only the `AdaskoTheBeAsT.Storage.*` and `AdaskoTheBeAsT.Messaging.*` packages your deployment uses. Neither the core package nor any `AdaskoTheBeAsT.Storage.*` package depends on native `libmagic`.

[🍳 Recipes](docs/recipes/README.md) · [🏛️ ADRs](docs/adr/README.md) · [📋 Storage Providers](docs/storage-providers.md) · [MIT license](LICENSE) · [Changelog](CHANGELOG.md)
