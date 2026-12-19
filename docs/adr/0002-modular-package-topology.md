# 0002: Modular NuGet package topology (`Source.*`, `Detector.*`, `Scanner.*`, `Storage.*`)

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

File transfer systems accumulate heavy, conflicting third-party SDKs (Azure SDK, AWS SDK, Google Cloud SDK, SSH.NET, FluentFTP, SMBLibrary, Grpc.AspNetCore, HotChocolate, native `libmagic`, YARA-X HTTP client). Shipping a monolithic library forces every consumer to take transitive cloud, GraphQL, gRPC, and native OS binary dependencies they do not use — inflating container images, causing diamond-dependency version conflicts, and breaking minimal/chiseled containers when native libraries are absent.

## Decision

Organize the suite into a minimal core plus strictly scoped extension packages following a consistent naming taxonomy:

- **`AdaskoTheBeAsT.FileTransfer`**: Core contracts (`IUploadStorage`, `IDownloadStorage`, `IUploadMimeDetector`, `IUploadScanner`, `IUploadProgress`), `UploadPipeline`, `UploadStaging`, `UploadMimePolicy`, composites, and local `DirectoryUploadStorage` / `DirectoryDownloadStorage`. **Zero dependency on ASP.NET Core, cloud SDKs, or native `libmagic`.**
- **`AdaskoTheBeAsT.FileTransfer.DependencyInjection`**: Fluent `AddFileTransfer` builder and keyed registry for both web and non-web hosts.
- **`AdaskoTheBeAsT.FileTransfer.AspNetCore`**: HTTP upload/download endpoints, `BufferedFormUploadSource`, SignalR progress hub.
- **`AdaskoTheBeAsT.FileTransfer.Source.*`**: Protocol-specific ingress adapters (`Multipart`, `Tus`, `Grpc`, `HotChocolate`).
- **`AdaskoTheBeAsT.FileTransfer.Detector.*`**: Content-based MIME detectors (`Libmagic`, `FileSignatures`, `ManagedCodeMimeTypes`).
- **`AdaskoTheBeAsT.FileTransfer.Scanner.*`**: Malware scanning engines (`ClamAV`, `YaraX`).
- **`AdaskoTheBeAsT.FileTransfer.Storage.*`**: One independent package per storage backend (15 external storage packages plus local disk in core).

Each `Storage.*` package (including `Storage.AzureBlob` and `Storage.SharePoint`) is explicitly decoupled from `Detector.Libmagic`; helper policies such as `UploadPolicy` accept any `IUploadMimeDetector`.

## Alternatives Considered

1. **Single monolithic package**: Simpler installation, but drags in 15+ cloud/protocol SDKs and native `libmagic` binaries into every microservice. Rejected.
2. **Grouped "Cloud" / "Enterprise" mega-packages**: Still forces AWS users to pull Azure/GCP SDKs and breaks minimal dependency audits. Rejected.

## Consequences

- ✅ Minimal container image size and clean SBOMs — apps install only the exact sources, detectors, scanners, and targets they run.
- ✅ Non-web workers and CLIs can consume `FileTransfer` + `DependencyInjection` + `Storage.*` without referencing `Microsoft.AspNetCore.App`.
- ✅ Pure-managed deployments work cleanly on chiseled/distroless Linux containers without native `libmagic`.
- ⚠️ More `.csproj` and `.nupkg` artifacts to build, version, and test in lockstep (mitigated by centralized `Directory.Build.props` and `AdaskoTheBeAsT.FileTransfer.slnx`).

## v2.0.0 Update (ADR 0021)

As of v2.0.0 ([ADR 0021](0021-pluggable-notification-transports-signalr-and-sse.md)), real-time notification transports are split into their own **`AdaskoTheBeAsT.FileTransfer.Notification.*`** package family (`Notification.SignalR` and `Notification.Sse`). `AdaskoTheBeAsT.FileTransfer.AspNetCore` no longer references or registers SignalR, and storage backends + malware engines now live in companion Layer 0/2 repositories (`AdaskoTheBeAsT.Storage.*`, `AdaskoTheBeAsT.Messaging.*`, `AdaskoTheBeAsT.FileScan.*`) bridged through `AdaskoTheBeAsT.FileTransfer`, `AsyncScan`, `JobStore.Dapper`, and `Scanner.FileScan`.
