# 📦 AdaskoTheBeAsT.FileTransfer

**One modular, security-first file transfer pipeline for .NET 10 and .NET 11.**

Compose named upload **sources** (`IFormFile`, streaming multipart, native Tus 1.0.0 resumable uploads, gRPC streaming, HotChocolate GraphQL `Upload`, or custom sources), named validation **pipelines** (private staging, single or parallel content-based MIME verification returning MIME type, canonical extension, and extension-match status via `Detector.Libmagic`, `Detector.FileSignatures`, or `Detector.ManagedCodeMimeTypes`, and single or multi-engine malware scanning via `Scanner.FileScan` supporting both in-process `IScanEngine` (ClamAV, YARA-X, YARA-X Remote, Composite) and remote `FileScan.WebApi`), and split named storage **targets** for both staged uploads (`IUploadStorage`) and zero-buffering streaming downloads (`IDownloadStorage`) across local/mounted disk, Azure Blob, SharePoint, OneDrive, S3/R2/MinIO, SFTP, FTPS/FTP, direct SMB2/SMB3, WebDAV, Azure Files, Google Cloud Storage, Google Drive, Dropbox, Box, JFrog Artifactory, and NuGet v3 feeds, as well as sequential or parallel composite multi-storage targets with per-store and aggregated-average progress and optional failover downloads. Every upload flows through the exact same zero-trust staged validation pipeline, and every download streams directly from storage with byte-range, ETag, and HTTP/gRPC security headers.

[🍳 Recipes](docs/recipes/README.md) · [🏛️ ADRs](docs/adr/README.md) · [Architecture](#architecture-at-a-glance) · [Quick start](#quick-start) · [MIME & Scanners](#choose-mime-detectors--malware-scanners) · [Upload sources](#choose-an-upload-source) · [Storage targets](#choose-a-storage-target) · [Streaming downloads](#streaming-downloads) · [SignalR progress](#follow-progress-with-signalr) · [Deployment](#deployment-checklist) · [Tests](#build-and-test) · [Package map](#package-map)

---

## 🍳 Recipe Cookbook & 🏛️ Architecture Decisions

Want a focused, copy-pasteable guide for your exact scenario — or the architectural rationale behind a design choice? Every recipe and ADR lives in `docs/`:

- **🍳 [Recipe Cookbook (`docs/recipes/`)](docs/recipes/README.md)** — 14 hands-on guides:
  - **Ingress:** [🚀 ASP.NET Core Quick Start](docs/recipes/quickstart-aspnet-core.md) · [🔁 Tus 1.0.0 Resumable](docs/recipes/tus-resumable-uploads.md) · [⚡ gRPC Streaming](docs/recipes/grpc-streaming-transfers.md) · [🔮 HotChocolate GraphQL](docs/recipes/graphql-hotchocolate-uploads.md)
  - **Verification:** [🔬 MIME Detection & Extension Checks](docs/recipes/mime-detection-and-extension-validation.md) · [🦠 ClamAV + YARA-X Parallel Scanning](docs/recipes/malware-scanning-clamav-yarax.md)
  - **Storage & HA:** [☁️ Cloud Object Storage](docs/recipes/cloud-object-storage.md) · [📂 Cloud Drives](docs/recipes/cloud-drives-and-collaboration.md) · [🔌 Enterprise Protocols & Shares](docs/recipes/enterprise-protocols-and-shares.md) · [📦 Artifactory & NuGet v3](docs/recipes/artifact-registries-artifactory-nuget.md) · [🔀 Multi-Storage Fan-Out & Failover](docs/recipes/multi-storage-fanout-and-failover.md)
  - **Downloads, UX & Testing:** [🌊 Streaming Downloads & IDOR Guard](docs/recipes/streaming-downloads-and-idor-protection.md) · [📡 SignalR, Angular & React](docs/recipes/realtime-progress-signalr-and-frontends.md) · [🧪 Non-Web Hosts, Plugins & Testing](docs/recipes/non-web-hosts-and-testing.md)
- **🏛️ [Architecture Decision Records (`docs/adr/`)](docs/adr/README.md)** — 14 ADRs documenting every major architectural, security, packaging, multi-storage, and verification decision in the repository.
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
        Scan{"🦠 Single / Parallel Scanners<br/>(ClamAV · YaraX — All Clean?)"}
        AllOk{"✅ Every File<br/>in Batch Valid?"}
        Reject["🚫 Reject Batch<br/>🧹 Purge Staging"]
        Auth --> Stage --> Mime
        Mime -->|"✅ Allowed"| Scan
        Mime -->|"❌ Spoofed / Blocked"| Reject
        Scan -->|"✅ Clean"| AllOk
        Scan -->|"☠️ Infected / Error"| Reject
        AllOk -->|"🔁 Next File"| Mime
    end

    subgraph Targets["🗄️ Pluggable Storage Targets"]
        direction TB
        T1["💾 Local & Mounted Disk<br/>(Disk · NFS · EFS · FSx · Filestore)"]
        T2["☁️ Cloud Object Storage<br/>(Azure Blob · S3/R2/MinIO · GCS)"]
        T3["📂 Cloud Drives & Libraries<br/>(SharePoint · OneDrive · GDrive · Dropbox · Box)"]
        T4["🔌 Protocols & File Shares<br/>(SFTP · FTPS/FTP · SMB2/3 · WebDAV · Azure Files)"]
        T5["📦 Artifact Registries & Composite HA<br/>(Artifactory · NuGet v3 · Parallel Multi-Storage)"]
    end

    Hub["📡 SignalR Hub<br/>Live Upload Progress"]

    S1 & S2 & S3 & S4 & S5 & S6 --> Auth
    AllOk -->|"🚀 Commit Verified Files"| T1 & T2 & T3 & T4 & T5
    Stage -.->|"📊 Receiving"| Hub
    Mime -.->|"🔬 CheckingMime"| Hub
    Scan -.->|"🦠 Scanning"| Hub
    AllOk -.->|"🚀 Storing / Completed"| Hub
```

### Atomic staging & best-effort rollback

MIME detection, ClamAV scanning, and the storage target all read the exact same privately staged file (eliminating TOCTOU races and giving targets like SharePoint, OneDrive, and Box an exact per-file byte length even when the request has no `Content-Length`).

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

**1. Add the packages to an existing ASP.NET Core app.** For local development against this repository, run `dotnet pack -c Release -o artifacts` here and configure the app to restore from `artifacts/` alongside its usual NuGet feeds. The local disk target is already included in core.

```powershell
dotnet add package AdaskoTheBeAsT.FileTransfer.AspNetCore --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.DependencyInjection --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Source.Multipart --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Scanner.FileScan --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileScan.Engine.ClamAV --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Detector.Libmagic --version 1.0.0
```

**2. Start a local scanner.** This example assumes the ASP.NET Core app runs on the host. Wait for `clamd` to finish loading its signatures before uploading. Only the host loopback interface is exposed.

```powershell
docker run --rm --name uploads-clamd -p 127.0.0.1:3310:3310 clamav/clamav:1.4
```

**3. Register sources, pipelines, targets, and routes.** Add this to `Program.cs` in an app that already configures bearer authentication. The authenticated principal must have a unique `ClaimTypes.NameIdentifier` and a `permission=files.write` claim for this example policy.

```csharp
using AdaskoTheBeAsT.FileTransfer;
using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileScan.Engine.ClamAV;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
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

app.MapUploadProgress("/hubs/uploads");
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
    T->>P: 🔬 Libmagic MIME + 🦠 ClamAV Scan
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

## Run the frontend demos

The [Nx workspace](frontend) has separate Angular and React apps. Each uses its own controls for buffered forms and streaming multipart:

| Framework | Library import | Demo |
| --- | --- | --- |
| Angular | `@adaskothebeast/angular/upload` | `http://127.0.0.1:4200` |
| React | `@adaskothebeast/react/upload` | `http://127.0.0.1:4201` |

From the repository root run `docker compose up --build`. The stack starts the [.NET minimal API](samples/UploadApi) alongside ClamAV and YARA-X (`adaskothebeast/yarax-webapi:chiseled`, running both scanners in parallel), waits for ClamAV, and publishes only the API on `127.0.0.1:53921`. It keeps uploads and scanner signatures in named volumes. The API uses a local-only demo cookie minted by `/demo/session`; replace it with real authentication before deployment.

With Node.js 24.15+ (see `frontend/package.json` for the supported ranges), run:

```powershell
cd frontend
npm ci
npm run start:angular
# In a separate terminal in frontend:
npm run start:react
```

Both apps proxy uploads and SignalR to the sample API. Try a non-empty plain text, PNG, or PDF file. Run `npm run build` to build both demos and the three libraries, and `npm test` to check the frontend request format. If you already run `clamd` locally, you can start the API outside Docker with `dotnet run --project samples/UploadApi -- --urls http://127.0.0.1:53921`.

For use in another app, install the framework package and `@adaskothebeast/upload-client`. Import `BufferedUpload` and `MultipartUpload` from the framework's `/upload` entry point. Configure each with its endpoint and hub URL, plus an optional `accessToken` callback. Angular takes an `[options]` input and emits `(uploaded)`; React takes props and calls `onUploaded`.

---

## Choose a storage target

Every storage package provides split upload (`*UploadStorage : IUploadStorage`) and download (`*DownloadStorage : IDownloadStorage`) classes with independent named target registries in `AddFileTransfer(...)`. Each storage provider lives in its own NuGet package so your app pulls in only the SDKs it uses:

- **`Add*Target("name", ...)`** — shorthand that registers **both** `IUploadStorage` and `IDownloadStorage` under the same target name.
- **`Add*UploadTarget("name", ...)`** — registers **upload-only** (`IUploadStorage`), e.g. for write-only dropboxes.
- **`Add*DownloadTarget("name", ...)`** — registers **download-only** (`IDownloadStorage`), e.g. for read-only replicas or CDN origins.
- **`Add*UploadStorage(...)` / `Add*DownloadStorage(...)`** — standalone `IServiceCollection` extensions for non-web or minimal DI hosts.

The target name passed to `MapValidatedUpload` or `MapFileDownload` is chosen by the app, not the caller. For example, use `"disk"` for one route, `"archive"` for SharePoint, and `"partner-ftps"` for B2B deliveries.

```mermaid
flowchart TD
    Need{"🧭 Where do your files live?"}
    Need -->|"💾 Local / Mounted Volume<br/>(Disk · NFS · EFS · FSx · Filestore)"| Dir["📁 DirectoryUploadStorage / DirectoryDownloadStorage<br/>(Built into core)"]
    Need -->|"☁️ Cloud Object Storage"| Obj["🪣 Azure Blob · S3 / R2 / MinIO · GCS"]
    Need -->|"📂 Cloud Drives & Docs"| Drive["🗂️ SharePoint · OneDrive · Google Drive · Dropbox · Box"]
    Need -->|"🔌 File Transfer Protocols"| Proto["🔐 SFTP (SSH) · FTPS / FTP · WebDAV (HTTPS)"]
    Need -->|"🏢 Corporate File Shares<br/>(No OS Mount Needed)"| Share["🖥️ SMB2 / SMB3 (Direct) · Azure Files (REST)"]
    Need -->|"📦 Artifact & Package Registries"| Reg["🐸 JFrog Artifactory · NuGet v3 Feeds"]
    Need -->|"🔀 High Availability / Multi-Store"| Multi["⚡ CompositeUploadStorage + CompositeDownloadStorage<br/>(Parallel Fan-Out · Rollback · Failover)"]
```

### Storage target comparison

| Target | Package | Builder extensions (`*Target` / `*UploadTarget` / `*DownloadTarget`) | No-overwrite upload guard | Streaming download capabilities |
| --- | --- | --- | --- | --- |
| 💾 Local / mounted directory | `AdaskoTheBeAsT.FileTransfer` + `.DependencyInjection` | `AddDirectory*("disk", dir)` | `.partial` + `File.Move(..., overwrite: false)` | Seekable `FileStream`, byte ranges, deterministic ETag |
| ☁️ Azure Blob Storage | `Storage.AzureBlob` | `AddAzureBlob*("blobs", ...)` | `If-None-Match: *` | Native streaming download, `HttpRange`, ETag `If-Match` |
| ☁️ S3 / S3-compatible | `Storage.S3` | `AddS3*("s3", ...)` | `IfNoneMatch: *` | Native `GetObjectAsync`, `ByteRange`, ETag `If-Match` |
| ☁️ Google Cloud Storage | `Storage.GoogleCloud` | `AddGoogleCloud*("gcs", ...)` | `ifGenerationMatch=0` | Backpressure-bounded `Pipe`, byte ranges, generation `If-Match` |
| 📂 SharePoint | `Storage.SharePoint` | `AddSharePoint*("archive", ...)` | `conflictBehavior: fail` | Graph streaming download, byte ranges, ETag, no auth on 302 |
| 📂 Microsoft OneDrive | `Storage.OneDrive` | `AddOneDrive*("onedrive", ...)` | `conflictBehavior: fail` | Graph streaming download, byte ranges, ETag, no auth on 302 |
| 📂 Google Drive | `Storage.GoogleDrive` | `AddGoogleDrive*("gdrive", ...)` | Pre-generated file ID | `alt=media&supportsAllDrives=true`, byte ranges, ETag |
| 📂 Dropbox | `Storage.Dropbox` | `AddDropbox*("dropbox", ...)` | `mode: add`, `strict_conflict: true` | `POST /2/files/download`, `Dropbox-API-Result`, rev `If-Match`, ranges |
| 📂 Box | `Storage.Box` | `AddBox*("box", ...)` | `409 item_name_in_use` + SHA-1 digests | Handles `202 Retry-After`, follows 302 without auth leak, byte ranges |
| 🔌 SFTP | `Storage.Sftp` | `AddSftp*("sftp", ...)` | `.partial` + `SSH_FXP_RENAME` | Pinned SHA-256 host key, direct seek + bounded range stream |
| 🔌 FTPS / FTP | `Storage.Ftp` | `AddFtp*("ftps", ...)` | `.partial` + non-overwriting move | Explicit TLS + cert pin, `REST` offset resume + bounded range stream |
| 🔌 WebDAV (RFC 4918) | `Storage.WebDav` | `AddWebDav*("webdav", ...)` | `.partial` + `MOVE` (`Overwrite: F`) | HTTPS `GET` streaming, `Range`, `If-Match` / `ETag` |
| 🏢 SMB2 / SMB3 (direct) | `Storage.Smb` | `AddSmb*("smb", ...)` | `FILE_CREATE` `.partial` + `ReplaceIfExists=false` | Direct SMB2/3 chunked `ReadFile` stream, byte ranges, no OS mount |
| 🏢 Azure Files | `Storage.AzureFiles` | `AddAzureFiles*("files", ...)` | `.partial` + rename `replace-if-exists: false` | Azure Files REST streaming, `x-ms-range`, ETag `If-Match` |
| 📦 JFrog Artifactory | `Storage.Artifactory` | `AddArtifactory*("jfrog", ...)` | `HEAD` create-only guard + `X-Checksum-Sha256` | HTTPS `GET` streaming, `Range`, `If-Match` / `ETag` / SHA-256 |
| 📦 NuGet v3 feed | `Storage.NuGet` | `AddNuGet*("nuget", ...)` | NuGet feed `409 Conflict` (`NativeNupkg` or `WrapContent`) | `PackageBaseAddress/3.0.0` streaming, `Range`, `If-Match`, optional unwrap |

### Combine named sources, pipelines, and targets in one app

To send PDFs to SharePoint while leaving the local-disk routes unchanged, install `AdaskoTheBeAsT.FileTransfer.Storage.SharePoint` and add the new pipeline and target inside `AddFileTransfer(...)` (assuming an `ISharePointStorageClient` and a `"write-archive"` authorization policy are registered):

```csharp
using AdaskoTheBeAsT.FileTransfer.Storage.SharePoint;

builder.Services.AddFileTransfer(ft => ft
    .AddPipeline("archive-pdfs", p => p
        .UseStaging("shared")
        .AllowMimeTypes("application/pdf")
        .UseLibmagicMimeDetector()
        .UseFileScanEngine(new FileScanEngineUploadScannerOptions
        {
            MaximumFileBytes = 10L * 1024 * 1024,
        }))
    .AddSharePointTarget(
        "archive",
        sp => sp.GetRequiredService<ISharePointStorageClient>(),
        folder: "Incoming"));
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
using AdaskoTheBeAsT.FileTransfer.Storage.WebDav;

builder.Services.AddFileTransfer(ft => ft
    .AddWebDavTarget("nextcloud", new WebDavUploadStorageOptions
    {
        BaseUri = new Uri("https://cloud.example.com/remote.php/dav/files/uploader/"),
        Directory = "incoming",
        EnsureDirectoryExists = true,
        AuthenticateAsync = WebDavAuthentication.Basic(username, appPassword),
    }));
```

#### 🔒 FTPS (Explicit TLS by default, optional SHA-256 certificate pinning)

```csharp
using AdaskoTheBeAsT.FileTransfer.Storage.Ftp;

builder.Services.AddFileTransfer(ft => ft
    .AddFtpTarget("partner-ftps", new FtpUploadStorageOptions
    {
        Host = "ftps.partner.example",
        Port = 21,
        Username = ftpUser,
        Password = ftpPassword,
        Directory = "/incoming",
        CertificateSha256 = "SHA256:...", // Optional pin; omits to use OS PKI validation
    }));
```

#### 🖥️ Direct SMB2 / SMB3 (Windows shares & NAS from Linux containers without OS mounts)

```csharp
using AdaskoTheBeAsT.FileTransfer.Storage.Smb;

builder.Services.AddFileTransfer(ft => ft
    .AddSmbTarget("nas-smb", new SmbUploadStorageOptions
    {
        Host = "fileserver.corp.local",
        ShareName = "uploads",
        Directory = "incoming",
        Domain = "CORP",
        Username = smbUser,
        Password = smbPassword,
        EnsureDirectoryExists = true,
    }));
```

#### 📦 Box (Direct multipart < 20 MiB + SHA-1 chunked upload sessions >= 20 MiB)

```csharp
using AdaskoTheBeAsT.FileTransfer.Storage.Box;

builder.Services.AddFileTransfer(ft => ft
    .AddBoxTarget("box", getBoxAccessToken, folderId: "123456789"));
```

#### ☁️ Microsoft OneDrive (Standalone package for Personal & Business via Microsoft Graph)

```csharp
using AdaskoTheBeAsT.FileTransfer.Storage.OneDrive;
using Azure.Identity;

builder.Services.AddFileTransfer(ft => ft
    .AddOneDriveTarget(
        "onedrive",
        _ => new DefaultAzureCredential(),
        OneDriveDriveTarget.User("alice@contoso.com"), // Or .Me() / .Drive(driveId)
        folder: "Incoming"));
```

#### 📦 JFrog Artifactory & NuGet v3 feed (and parallel multi-storage with failover download)

```csharp
using AdaskoTheBeAsT.FileTransfer.Storage.Artifactory;
using AdaskoTheBeAsT.FileTransfer.Storage.NuGet;

builder.Services.AddFileTransfer(ft => ft
    .AddArtifactoryTarget("jfrog", new ArtifactoryStorageOptions
    {
        BaseUri = new Uri("https://company.jfrog.io/artifactory/"),
        Repository = "uploads-generic-local",
        Prefix = "incoming",
        AuthenticateAsync = ArtifactoryAuthentication.AccessToken(jfrogToken),
    })
    .AddNuGetTarget("nuget-mirror", new NuGetStorageOptions
    {
        ServiceIndexUri = new Uri("https://packages.example.com/v3/index.json"),
        PackageMode = NuGetPackageMode.WrapContent, // Or NuGetPackageMode.NativeNupkg (default)
        AuthenticateAsync = NuGetAuthentication.ApiKey(nugetApiKey),
    })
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

Use a private blob container and a credential with the required data-plane permissions. The SharePoint folder must already exist; supply the Microsoft Graph **drive ID**, not the site ID. Neither `Storage.AzureBlob` nor `Storage.SharePoint` depends on native libmagic; when using `BlobStorageClient` or `SharePointStorageClient` directly outside `UploadPipeline`, pass any `IUploadMimeDetector` to `UploadPolicy` if you want client-side MIME enforcement in addition to size limits. For another destination, implement `IUploadStorage` and register it with `AddTarget<T>("name")`: write from the validated stream, return a receipt only after confirmation, and use the receipt to roll back.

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

Register an upload/download target (with `Add*Target` or `Add*DownloadTarget`) and map a `GET`/`HEAD` route using `MapFileDownload`. Always supply `ResolveFileAsync` to enforce per-user or per-tenant ownership before touching storage (preventing IDOR):

```csharp
using System.Security.Claims;
using AdaskoTheBeAsT.FileTransfer.AspNetCore;

builder.Services.AddAuthorizationBuilder()
    .AddPolicy("read-uploads", policy => policy.RequireClaim("permission", "files.read"));

// Register both upload & download under "blobs", or split upload-only & download-only:
builder.Services.AddFileTransfer(ft => ft
    .AddAspNetCoreEndpoints()
    .AddAzureBlobUploadTarget("ingest", ingestContainer, "incoming/")
    .AddAzureBlobDownloadTarget("archive-read", replicaContainer, "incoming/"));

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

## Follow progress with SignalR

Connect with the same authenticated identity as the upload request. Listen for `UploadProgressDetailed(operationId, stage, fileNumber, bytes, totalBytes, percentage)` and filter by the UUID you send in `X-Upload-Id`. The original five-argument `UploadProgress` event is still sent. Subscribe to just one event.

| Stage | What to display |
| --- | --- |
| 📥 `Receiving` | Progress from 0% to 100%. With a streaming manifest this counts file bytes; otherwise it counts request-body bytes, including framing and fields. If neither a manifest nor `Content-Length` is available, show an indeterminate bar until reception finishes at 100%. |
| 🔬 `CheckingMime` | Checking the actual MIME type for the current file. |
| 🦠 `Scanning` | Waiting for the ClamAV verdict for the current file. |
| 🚀 `Storing` | Percentage of file bytes transferred to the final destination across the whole batch. 100% means the destination has confirmed every write. |
| ✅ `Completed`, 🚫 `Rejected`, 💥 `Failed`, 🛑 `Canceled` | Terminal status. Use the HTTP response to determine the result. |

`percentage` is a whole number or `null`. MIME detection and ClamAV report the current step, not a percentage. `fileNumber` is one-based for checks and final storage. Small or fast transfers can jump straight from 0% to 100%.

### Progress stage lifecycle

```mermaid
stateDiagram-v2
    state "📥 Receiving (0..100%)" as Receiving
    state "🔬 CheckingMime" as CheckingMime
    state "🦠 Scanning (ClamAV)" as Scanning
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

### Real-time SignalR flow

```mermaid
sequenceDiagram
    participant C as 🧑‍💻 Client
    participant A as 🚪 Upload Endpoint
    participant P as 🛡️ Shared Pipeline
    participant H as 📡 SignalR Hub
    participant S as 🗄️ Storage Target

    C->>H: 🔐 Connect with bearer token / cookie
    C->>A: 📤 POST upload with X-Upload-Id
    A->>P: 📦 Begin staged batch
    P-->>H: 📥 Receiving (0..100%)
    H-->>C: 📊 Live reception progress
    P-->>H: 🔬 CheckingMime & 🦠 Scanning per file
    H-->>C: 🔍 Validation stage updates

    alt ✅ Every file passes MIME & ClamAV
        P->>S: 🚀 Stream verified files
        P-->>H: 🚀 Storing (batch %)
        H-->>C: 📈 Storage transfer progress
        S-->>P: 🧾 StorageReceipts
        P-->>H: ✅ Completed
        H-->>C: 🎉 Done for operationId
        P-->>A: 📦 Files, receipts, and fields
        A-->>C: ✅ 200 OK JSON
    else 🚫 Rejected, 💥 Failed, or 🛑 Canceled
        P-->>H: 🚨 Terminal stage (Rejected / Failed / Canceled)
        H-->>C: 🔔 Best-effort terminal update
        P-->>A: 🧹 Clean staging & surface error
        A-->>C: 🚫 413 / 415 / 422 / 503 response
    end
```

```javascript
import { HubConnectionBuilder } from "@microsoft/signalr";

export async function upload(file, getAccessToken, onProgress) {
    const operationId = crypto.randomUUID();
    const hub = new HubConnectionBuilder()
        .withUrl("/hubs/uploads", { accessTokenFactory: getAccessToken })
        .build();

    hub.on("UploadProgressDetailed", (id, stage, fileNumber, bytes, totalBytes, percentage) => {
        if (id === operationId) {
            onProgress({ stage, fileNumber, bytes, totalBytes, percentage });
        }
    });

    await hub.start();
    try {
        const body = new FormData();
        body.append("files", file);
        const response = await fetch("/uploads/stream", {
            method: "POST",
            headers: {
                Authorization: `Bearer ${await getAccessToken()}`,
                "X-Upload-Id": operationId,
            },
            body,
        });
        if (!response.ok) {
            throw new Error(`Upload failed: HTTP ${response.status}`);
        }
        return await response.json();
    } finally {
        await hub.stop();
    }
}
```

Events are best effort and aren't replayed. If you implement a custom `IUploadStorage`, override the `StoreAsync` overload with `IProgress<long>` to report intermediate bytes for the current file. Without it, storage progress advances when each file is confirmed.

Configure JWT bearer authentication to accept SignalR's `access_token` query parameter **only on the hub route** for browser transports that need it. Use HTTPS and avoid logging that query value. The default SignalR user-ID provider and upload endpoint must agree on a unique `ClaimTypes.NameIdentifier` across accepted issuers and tenants. Use scale-out when the hub and upload can land on different instances.

---

## Deployment checklist

- **Private scanner.** Run `clamd` as a separate service or sidecar on loopback or a restricted service network. In production, don't publish port `3310`. Its TCP listener has no native authentication or encryption. Keep signatures current and protect traffic that crosses a trust boundary.
- **Verified scan limits.** Align `StreamMaxLength`, `MaxFileSize`, and `MaxScanSize`. Enable `AlertExceedsMax` and `AlertEncrypted` to surface supported inspection limits and encrypted content. Reject unverified formats if your policy requires full inspection. A clean verdict isn't proof that a file is harmless.
- **2 GiB is the upload ceiling, not a promise from ClamAV.** ClamAV documents an approximately 2 GB single-file engine ceiling. Use a lower verified scanner cap unless your deployed engine and configuration can scan exactly **2,147,483,648 bytes**. Don't substitute independent chunk scans for a full-file scan.
- **Private staging.** Give each app process its own application-owned staging directory outside the web root. Budget for staging, buffered ASP.NET Core temp files, and ClamAV's temporary storage. Schedule `UploadStaging.RemoveAbandonedWorkspaces` to remove stale workspaces after crashes.
- **Authorization and ingress.** Require an appropriate policy for each configured target. If using cookies, provide CSRF protection that validates a header without parsing the form. Align server and proxy size limits and timeouts. For a failed or interrupted request, handle retries in your app; the upload endpoint is not resumable (use `Source.Tus` when resumability is required).

The scanner adapter uses [ClamAV's documented `INSTREAM` protocol](https://docs.clamav.net/manual/Usage/ClamdProtocol.html#instream) with bounded replies, 64-bit byte counts, and a cancellable deadline. [The architecture decision](docs/adr/0001-upload-pipeline.md) explains why it does not depend on nClam.

---

## Build and test

Use the .NET 11 SDK and both ASP.NET Core runtimes. The `.Detector.Libmagic` package and its tests use native libmagic. Check the [runtime requirements](https://www.nuget.org/packages/Mime) for your platform.

```powershell
dotnet test -c Release
dotnet pack -c Release -o artifacts
```

```mermaid
flowchart LR
    Suite["🧪 Test Pyramid<br/>(44 Projects · net10.0 + net11.0)"]
    Suite -->|"⚡ Milliseconds"| Unit["🧩 25 Unit Test Suites<br/>Isolated mocks, policy & DI"]
    Suite -->|"🌐 Real Kestrel"| Kestrel["🚀 4 Full-Stack Suites<br/>HTTP/1.1 · HTTP/2 · SignalR · Tus · gRPC · GraphQL"]
    Suite -->|"🐳 Live Docker"| Containers["📦 9 Testcontainers Suites<br/>Azurite · MinIO · FakeGCS · SFTP · FTPS · Samba · WebDAV · ClamAV · YaraX"]
    Suite -->|"🔌 Wire-Level HTTP"| WireMock["🛰️ 6 WireMock.Net Suites<br/>Azure Files · SharePoint · OneDrive · GDrive · Dropbox · Box"]
```

- **`test/unit/`:** one `.Test` project per library (27 unit test projects). Each project targets .NET 10 and .NET 11 and references the library it tests.
- **`test/integ/`:** 22 integration test projects covering every transport, detector, scanner, storage backend, and the hardened sample API:
  - **ASP.NET Core, sample OWASP security & full-stack sources (real Kestrel + `Detector.Libmagic`):** [ASP.NET Core endpoint, Alba + Reqnroll, and SignalR checks](test/integ/AdaskoTheBeAsT.FileTransfer.AspNetCore.IntegrationTest/UploadPolicy.feature), `UploadApi.IntegrationTest` (OWASP security headers, HSTS/`__Host-` cookies, `AllowedHosts`, rate limiting, `X-Correlation-ID`, sanitized RFC 9457 fallback errors, health probes), `Source.Tus.IntegrationTest` (HTTP/1.1 resumable uploads + SHA-256 checksums), `Source.Grpc.IntegrationTest` (HTTP/2 streaming + progress), and `Source.HotChocolate.IntegrationTest` (GraphQL multipart uploads + error mapping).
  - **Testcontainers (auto-skipped when Linux Docker containers are unavailable; set `FILETRANSFER_SKIP_DOCKER_TESTS=1` to force-skip):** `Storage.AzureBlob.IntegrationTest` (Azurite), `Storage.S3.IntegrationTest` (MinIO + [opt-in live S3/R2/MinIO](docs/storage-providers.md#test-aws-s3-r2-and-minio-separately)), `Storage.GoogleCloud.IntegrationTest` (FakeGcsServer), `Storage.Sftp.IntegrationTest` (OpenSSH SFTP with pinned host-key verification), `Storage.Ftp.IntegrationTest` (Explicit FTPS with pinned SHA-256 TLS certificate), `Storage.Smb.IntegrationTest` (Samba SMB3), `Storage.WebDav.IntegrationTest` (Apache `mod_dav` + HTTPS WireMock checks), and `Scanner.FileScan.IntegrationTest` (`clamav/clamav:1.4`, `adaskothebeast/yarax-webapi:chiseled`, `CompositeScanEngine`, and FileScan HTTP WireMock.Net wire checks).
  - **WireMock.Net HTTP wire-level suites:** `Storage.AzureFiles.IntegrationTest`, `Storage.SharePoint.IntegrationTest`, `Storage.OneDrive.IntegrationTest`, `Storage.GoogleDrive.IntegrationTest`, `Storage.Dropbox.IntegrationTest`, `Storage.Box.IntegrationTest`, `Storage.Artifactory.IntegrationTest`, and `Storage.NuGet.IntegrationTest`.
- **Opt-in live ClamAV:** wait until your local scanner is ready, set `UPLOADS_CLAMD_TEST_PORT` to its port, and rerun `dotnet test -c Release`.
- **Opt-in 2 GiB boundary:** run the command below to exercise exactly 2 GiB and one byte over through Kestrel. It uses a test scanner and target, so it doesn't verify ClamAV's large-file capability. Allow 2 GiB of staging space per concurrently tested target.

```powershell
$env:UPLOADS_LARGE_TESTS = "1"
dotnet test --project test/integ/AdaskoTheBeAsT.FileTransfer.AspNetCore.IntegrationTest/AdaskoTheBeAsT.FileTransfer.AspNetCore.IntegrationTest.csproj -c Release -- --filter-trait 'Category=LargeUpload'
```

Normal builds treat warnings as errors. To review FileTransfer against Interop's additional analyzer rules without failing the build on existing findings, run `dotnet build -p:UseInteropAnalyzers=true -p:TreatWarningsAsErrors=false`.

---

## Package map

| Package | Owns |
| --- | --- |
| `AdaskoTheBeAsT.FileTransfer` | Core upload/download contracts (`IUploadStorage`, `IDownloadStorage`), pipeline, staging, MIME policy, and local directory upload & download storage |
| `AdaskoTheBeAsT.FileTransfer.DependencyInjection` | `AddFileTransfer` fluent builder, independent upload/download target registries, and named pipeline/target wiring for web and non-web hosts |
| `AdaskoTheBeAsT.FileTransfer.Detector.FileSignatures` | Pure-managed content-based MIME detection with `FileSignatures` (binary, archive, OOXML, and custom formats) |
| `AdaskoTheBeAsT.FileTransfer.Detector.Libmagic` | Content-based MIME detection with native `libmagic` |
| `AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes` | Zero-dependency pure-managed content-based MIME detection with `ManagedCode.MimeTypes` |
| `AdaskoTheBeAsT.FileTransfer.Scanner.FileScan` | Unified Layer 2 malware scanner adapter supporting both in-process `IScanEngine` (`ClamAV`, `YaraX`, `YaraX.Remote`, `Composite`) and remote `FileScan.WebApi` HTTP clients |
| `AdaskoTheBeAsT.FileTransfer.AspNetCore` | `IHttpUploadSource`, `BufferedFormUploadSource`, `IHttpUploadExecutor`, `IHttpDownloadExecutor`, `MapValidatedUpload`, `MapFileDownload`, authorization, and SignalR |
| `AdaskoTheBeAsT.FileTransfer.Source.Multipart` | Streaming `MultipartReader` upload source plugin (`StreamingMultipartUploadSource`) |
| `AdaskoTheBeAsT.FileTransfer.Source.Tus` | Native Tus 1.0.0 resumable upload source (`ITusUploadStore`, `DiskTusUploadStore`, `MapTusUpload`) |
| `AdaskoTheBeAsT.FileTransfer.Source.Grpc` | gRPC upload & streaming download service (`FileTransferGrpcService` turnkey proto + `IGrpcUploadExecutor` / `IGrpcDownloadExecutor`) |
| `AdaskoTheBeAsT.FileTransfer.Source.HotChocolate` | HotChocolate 16 GraphQL `Upload` scalar source (`IHotChocolateUploadExecutor`, `HotChocolateUploadErrorFilter`) |
| `AdaskoTheBeAsT.FileTransfer.Storage.AzureBlob` | Azure Blob Storage client, `AzureBlobUploadStorage`, and `AzureBlobDownloadStorage` |
| `AdaskoTheBeAsT.FileTransfer.Storage.SharePoint` | SharePoint (Microsoft Graph) client, `SharePointUploadStorage`, and `SharePointDownloadStorage` |
| `AdaskoTheBeAsT.FileTransfer.Storage.OneDrive` | Microsoft OneDrive (Personal & Business via Microsoft Graph) `OneDriveUploadStorage`, `OneDriveDownloadStorage`, and drive resolver |
| `AdaskoTheBeAsT.FileTransfer.Storage.S3` | S3 / S3-compatible `S3UploadStorage` and `S3DownloadStorage` (AWS S3, Cloudflare R2, MinIO) |
| `AdaskoTheBeAsT.FileTransfer.Storage.Sftp` | SFTP `SftpUploadStorage` and `SftpDownloadStorage` with pinned SHA-256 host keys |
| `AdaskoTheBeAsT.FileTransfer.Storage.Ftp` | FTPS (TLS-by-default with optional SHA-256 cert pinning) and opt-in FTP upload & download adapters |
| `AdaskoTheBeAsT.FileTransfer.Storage.Smb` | Direct SMB2/SMB3 `SmbUploadStorage` and `SmbDownloadStorage` without requiring OS CIFS mounts |
| `AdaskoTheBeAsT.FileTransfer.Storage.WebDav` | RFC 4918 WebDAV `WebDavUploadStorage` (`PUT` `.partial` + `MOVE` `Overwrite: F`) and `WebDavDownloadStorage` |
| `AdaskoTheBeAsT.FileTransfer.Storage.AzureFiles` | Azure Files (SMB share) `AzureFilesUploadStorage` and `AzureFilesDownloadStorage` |
| `AdaskoTheBeAsT.FileTransfer.Storage.GoogleCloud` | Google Cloud Storage `GoogleCloudUploadStorage` and `GoogleCloudDownloadStorage` |
| `AdaskoTheBeAsT.FileTransfer.Storage.GoogleDrive` | Google Drive resumable upload and streaming download adapters |
| `AdaskoTheBeAsT.FileTransfer.Storage.Dropbox` | Dropbox upload-session and streaming download adapters |
| `AdaskoTheBeAsT.FileTransfer.Storage.Box` | Box direct/chunked upload-session (SHA-1) and streaming download adapters |
| `AdaskoTheBeAsT.FileTransfer.Storage.Artifactory` | JFrog Artifactory `ArtifactoryUploadStorage` (`PUT` + `X-Checksum-Sha256` + matrix properties) and `ArtifactoryDownloadStorage` |
| `AdaskoTheBeAsT.FileTransfer.Storage.NuGet` | NuGet v3 feed `NuGetUploadStorage` (`PackagePublish/2.0.0`, `NativeNupkg` and `WrapContent`) and `NuGetDownloadStorage` (`PackageBaseAddress/3.0.0`) |

The packages build together and don't depend on the earlier standalone AdaskoTheBeAsT packages. Start with `.AspNetCore`, `.DependencyInjection`, one or more `Detector.*` packages (`.Detector.Libmagic`, `.Detector.FileSignatures`, or `.Detector.ManagedCodeMimeTypes`), `.Scanner.FileScan` (paired with either your chosen in-process `FileScan.Engine.*` package(s) or a remote `FileScan.WebApi`), and the `Source.*` packages you need, then add only the `Storage.*` target packages you use. Neither the core package nor any `Storage.*` package depends on native libmagic.

[🍳 Recipes](docs/recipes/README.md) · [🏛️ ADRs](docs/adr/README.md) · [📋 Storage Providers](docs/storage-providers.md) · [MIT license](LICENSE) · [Changelog](CHANGELOG.md)
