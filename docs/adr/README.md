# 🏛️ Architecture Decision Records (ADRs)

This directory records the architectural decisions that shape **AdaskoTheBeAsT.FileTransfer** — why each boundary, protocol, security invariant, and package split exists, what alternatives were rejected, and what trade-offs we accept.

Looking for copy-pasteable guides? Jump over to the [🍳 Recipe Cookbook](../recipes/README.md).

---

## 📚 ADR Index

| ADR | Title | Status | Area |
| --- | --- | --- | --- |
| [0001](0001-upload-pipeline.md) | Stage once and scan before publishing (direct `zINSTREAM` over `nClam`) | Accepted | Pipeline & ClamAV |
| [0002](0002-modular-package-topology.md) | Modular NuGet package topology (`Source.*`, `Detector.*`, `Scanner.*`, `Storage.*`) | Accepted | Packaging & Dependencies |
| [0003](0003-fluent-keyed-di-registry-and-startup-validation.md) | Fluent `AddFileTransfer` keyed DI registry, `Replace*` overrides & startup validation | Accepted | Dependency Injection |
| [0004](0004-split-upload-download-storage-contracts-and-zero-buffer-streaming.md) | Split `IUploadStorage` / `IDownloadStorage`, zero-buffer streaming & mandatory IDOR guard | Accepted | Storage & Downloads |
| [0005](0005-create-only-writes-and-best-effort-rollback.md) | Server-generated keys, conditional create-only writes & best-effort rollback | Accepted | Data Integrity |
| [0006](0006-three-field-mime-detection-and-pluggable-detectors.md) | Three-field MIME detection (`MimeType`, `Extension`, `ExtensionMatchesMimeType`) & pluggable detectors | Accepted | Content Verification |
| [0007](0007-multi-detector-and-multi-scanner-composition.md) | Multi-detector & multi-scanner composition with zero-copy `ConcurrentStreamViews` | Accepted | Security Composition |
| [0008](0008-yarax-http-malware-scanner-integration.md) | YARA-X HTTP malware scanner via `AdaskoTheBeAsT.YaraX.Client.Http` | Superseded by 0019 | Malware Scanning |
| [0009](0009-composite-multi-storage-write-policies-and-failover-download.md) | Composite multi-storage write policies, per-store + avg progress & failover downloads | Accepted | High Availability |
| [0010](0010-multi-protocol-ingress-sources.md) | Multi-protocol ingress sources (Buffered, Streaming + Manifest, Tus 1.0.0, gRPC, HotChocolate) | Accepted | Ingress Protocols |
| [0011](0011-realtime-progress-and-signalr-security.md) | Real-time progress contracts, SignalR events & user-scoped authorization | Accepted | UX & Security |
| [0012](0012-network-transport-and-protocol-hardening.md) | Transport & protocol hardening (HTTPS, redirect-safe OAuth, pinned SSH/TLS, direct SMB2/3) | Accepted | Network Security |
| [0013](0013-artifact-registry-storage-backends.md) | Artifact registry storage backends (JFrog Artifactory & NuGet v3 feeds) | Accepted | Artifact Storage |
| [0014](0014-build-quality-multitargeting-and-verification-strategy.md) | `.NET 10`/`.NET 11` multi-targeting, strict analyzer gates & tiered verification | Accepted | Quality & CI |
| [0015](0015-staged-fast-path-sha256-and-telemetry.md) | Zero-copy staged scanner fast path (`IStagedUploadScanner`), incremental SHA-256 & OpenTelemetry | Accepted | Performance & Observability |
| [0016](0016-deferred-preliminary-store-worker-mode-2a.md) | Mode 2A deferred preliminary-store worker, job lifecycle & async Minimal API endpoints | Accepted | Async Uploads (Mode 2A) |
| [0017](0017-async-cloud-scan-verdict-pipeline-mode-2b.md) | Mode 2B cloud async scan/verdict pipeline, multi-engine quorum & zero-egress promotion | Accepted | Cloud Async Scan (Mode 2B) |
| [0018](0018-direct-to-cloud-hybrid-routing-and-domain-events.md) | Mode 3 direct-to-cloud presigned uploads, hybrid threshold routing & domain events | Accepted | Direct Uploads & Events |
| [0019](0019-consolidate-malware-scanners-on-filescan.md) | Consolidate malware scanners on `AdaskoTheBeAsT.FileTransfer.Scanner.FileScan` (in-process `IScanEngine` + remote HTTP) | Accepted | Malware Scanning |
| [0020](0020-durable-upload-job-store-dapper.md) | Durable multi-pod `IUploadJobStore` via Dapper (`JobStore.Dapper`) with row-version CAS & pluggable SQL dialects | Accepted | Persistence & Multi-Pod |
| [0021](0021-pluggable-notification-transports-signalr-and-sse.md) | Pluggable notification transports (`Notification.SignalR` & `Notification.Sse`) with unified JSON wire schema & zero-dependency SSE frontend | Accepted | Notifications & UX |

---

[⬅️ Back to README](../../README.md) · [🍳 Recipe Cookbook](../recipes/README.md)
