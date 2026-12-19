# 🍳 AdaskoTheBeAsT.FileTransfer Recipe Cookbook

Welcome to the hands-on cookbook! Every recipe below is a focused, copy-pasteable guide covering one real-world scenario — complete with required NuGet packages, working .NET 10 / .NET 11 code, client examples, security guardrails, and common pitfalls to avoid.

Looking for the *"why"* behind the design? Check out the [🏛️ Architecture Decision Records (ADRs)](../adr/README.md).

---

## 🧭 Find Your Recipe

### 📥 Upload Protocols & Endpoints

| Recipe | What you'll build | Key packages |
| --- | --- | --- |
| 🚀 [ASP.NET Core Quick Start (Buffered & Streaming Multipart)](quickstart-aspnet-core.md) | End-to-end validated HTTP upload endpoints with `MapValidatedUpload`, `IHttpUploadExecutor`, and file-size manifests | `AspNetCore`, `DependencyInjection`, `Source.Multipart` |
| 🔁 [Resumable Uploads with Native Tus 1.0.0](tus-resumable-uploads.md) | Pause/resume chunked uploads over flaky networks with SHA-256 verification and restart recovery | `Source.Tus`, `DependencyInjection` |
| ⚡ [gRPC Streaming Uploads & Downloads](grpc-streaming-transfers.md) | Turnkey HTTP/2 client/bidi/server streaming RPCs plus bring-your-own-`.proto` executors | `Source.Grpc`, `DependencyInjection` |
| 🔮 [GraphQL Uploads with HotChocolate 16](graphql-hotchocolate-uploads.md) | `Upload` scalar mutations backed by the zero-trust pipeline and structured `FILE_TRANSFER_*` errors | `Source.HotChocolate`, `DependencyInjection` |

### 🛡️ Content Verification & Malware Defense

| Recipe | What you'll build | Key packages |
| --- | --- | --- |
| 🔬 [Multi-Layer MIME Detection & Extension Validation](mime-detection-and-extension-validation.md) | Combine native `libmagic` and pure-managed detectors in parallel with 3-field MIME/extension checks | `Detector.Libmagic`, `Detector.FileSignatures`, `Detector.ManagedCodeMimeTypes` |
| 🦠 [Dual-Engine Malware Scanning (ClamAV + YARA-X)](malware-scanning-clamav-yarax.md) | Run `clamd` and YARA-X in-process or remotely via `Scanner.FileScan` with fail-closed limits and Docker Compose | `Scanner.FileScan`, `FileScan.Engine.*` |
| ⚡ [Async Scanning (Mode 2A/2B), Direct-to-Cloud (Mode 3) & Hybrid Routing](async-scanning-and-direct-uploads.md) | Decoupled `202 Accepted` workers, durable Dapper multi-pod job store, `FileScan.Worker` messaging + HMAC webhooks, presigned direct uploads & domain events | `AspNetCore`, `AsyncScan`, `JobStore.Dapper`, `Scanner.FileScan` |

### 🗄️ Storage Targets & Multi-Storage High Availability

Cloud, drive, protocol, and artifact-registry storage targets live in the companion Layer 0 **`AdaskoTheBeAsT.Storage.*`** NuGet packages and plug into `AddFileTransfer(...)` via `AddNamedStorageTarget` / `AddStorageTarget`:

| Recipe | What you'll build | Key packages |
| --- | --- | --- |
| ☁️ [Cloud Object Storage (Azure Blob, S3 / R2 / MinIO, GCS)](cloud-object-storage.md) | Create-only uploads, ETag/generation rollback, and streaming downloads on cloud object stores | `AdaskoTheBeAsT.Storage.AzureBlob`, `AwsS3`, `GoogleCloud` |
| 📂 [Cloud Drives (SharePoint, OneDrive, Google Drive, Dropbox, Box)](cloud-drives-and-collaboration.md) | Microsoft Graph, Google Drive, Dropbox, and Box integrations with redirect-safe OAuth | `AdaskoTheBeAsT.Storage.SharePoint`, `OneDrive`, `GoogleDrive`, `Dropbox`, `Box` |
| 🔌 [Enterprise Protocols & Shares (SFTP, FTPS, SMB2/3, WebDAV, Azure Files)](enterprise-protocols-and-shares.md) | Pinned host keys, explicit TLS, container-native SMB3 (no OS mount), WebDAV, and Azure Files | `AdaskoTheBeAsT.Storage.Sftp`, `Ftp`, `Smb`, `WebDav`, `AzureFiles` |
| 📦 [Artifact Registries (JFrog Artifactory & NuGet v3 Feeds)](artifact-registries-artifactory-nuget.md) | Deploy with SHA-256 & matrix properties to Artifactory, or push native/wrapped packages to NuGet v3 | `AdaskoTheBeAsT.Storage.Artifactory`, `NuGet` |
| 🔀 [Multi-Storage Fan-Out, Write Policies & Failover Downloads](multi-storage-fanout-and-failover.md) | Parallel multi-store replication (`AllMustSucceed`, `PrimaryRequired`, `Quorum`), per-store + avg progress, and download failover | `AdaskoTheBeAsT.FileTransfer`, `DependencyInjection` |

### 🌊 Downloads, Live UX & Engineering Patterns

| Recipe | What you'll build | Key packages |
| --- | --- | --- |
| 🌊 [Zero-Buffer Streaming Downloads & IDOR Protection](streaming-downloads-and-idor-protection.md) | Hardened `GET`/`HEAD` endpoints with byte ranges, ETags, `ResolveFileAsync`, and split read/write targets | `AspNetCore`, `DependencyInjection` |
| 📡 [Real-Time Progress with SSE, SignalR, Angular & React](realtime-progress-signalr-and-frontends.md) | Live batch, file, and per-store progress over SSE and/or SignalR plus ready-made Angular and React components | `Notification.Sse`, `Notification.SignalR`, `@adaskothebeast/*` |
| 🧪 [Non-Web Hosts, Custom Plugins & Testing Overrides](non-web-hosts-and-testing.md) | Worker services, custom `IUploadStorage` / `IDownloadStorage` / detectors / scanners, and `Replace*` test doubles | `AdaskoTheBeAsT.FileTransfer`, `DependencyInjection` |

---

## 💡 Conventions Used Across Recipes

- 🔐 **Zero-trust defaults**: Every recipe treats client filenames and `Content-Type` headers as untrusted input. Storage targets write under server-generated keys only after MIME and malware checks succeed.
- 🎯 **Split upload & download naming**: Built-in disk targets expose `AddDirectoryTarget`, `AddDirectoryUploadTarget`, and `AddDirectoryDownloadTarget`. For Layer 0 `AdaskoTheBeAsT.Storage.*` providers, register the store with `builder.Services.AddStorage*` and bridge it with `AddNamedStorageTarget(name, enableUpload: ..., enableDownload: ...)` (or `AddStorageWriteTarget` / `AddStorageReadTarget`) whenever you want write-only dropboxes or read-only replicas.
- ⚙️ **Local package feed**: To test the 15 packages built straight from this repo against NuGet.org dependencies, run `dotnet pack AdaskoTheBeAsT.FileTransfer.slnx -c Release -o artifacts -p:UseLocalStorageProjects=false -p:UseLocalMessagingProjects=false -p:UseLocalFileScanProjects=false` and add `./artifacts` as a local NuGet source.

[⬅️ Back to README](../../README.md) · [🏛️ Read the ADRs](../adr/README.md)
