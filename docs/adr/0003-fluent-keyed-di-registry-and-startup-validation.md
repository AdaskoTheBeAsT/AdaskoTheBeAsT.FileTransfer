# 0003: Fluent `AddFileTransfer` keyed DI registry, `Replace*` overrides & startup validation

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

Real applications frequently combine multiple upload protocols, different MIME/size policies (e.g., `"avatars"` vs `"legal-pdfs"`), shared staging admission budgets, and multiple storage backends (including split upload-only and download-only targets and composite multi-storage targets). Wiring all of these via raw `IServiceCollection` calls is error-prone: typos in target names fail only at request time, duplicate registrations silently shadow earlier services, and integration tests struggle to swap one dependency cleanly.

## Decision

Introduce a unified fluent builder (`services.AddFileTransfer(ft => ...)`) backed by .NET Keyed DI (`GetRequiredKeyedService<T>(name)`) and a centralized `FileTransferRegistry`:

1. **Named registries per concept**: Separate registries for **staging** (`UploadStaging`), **pipelines** (`UploadPipeline`), **sources** (`IHttpUploadSource`), **upload targets** (`IUploadStorage`), and **download targets** (`IDownloadStorage`).
2. **Fail-fast duplicate detection**: Calling `Add*` twice with the same name throws at registration time rather than silently overwriting.
3. **Explicit `Replace*` test hooks**: `ReplaceStaging`, `ReplacePipeline`, `ReplaceSource`, `ReplaceTarget`, `ReplaceDownloadTarget`, and `ReplaceComposite*` allow test suites to override any named registration cleanly while keeping production registrations strict.
4. **Startup cross-reference validation**: `FileTransferRegistry.Validate()` and endpoint mapping (`MapValidatedUpload`, `MapFileDownload`, `MapTusUpload`, etc.) verify that referenced staging budgets, pipelines, sources, upload targets, download targets, and composite member targets actually exist — catching misconfigurations at startup instead of in production traffic.
5. **Narrowest lifetime propagation**: Composite registrations automatically inherit the narrowest `ServiceLifetime` (`Transient` < `Scoped` < `Singleton`) of their member targets to prevent captive-dependency bugs.

## Alternatives Considered

1. **Unkeyed DI / marker interfaces per target**: Forces developers to create boilerplate wrapper classes for every target instance. Rejected.
2. **Last-write-wins registrations**: Masks accidental name collisions between feature modules. Rejected in favor of explicit `Add*` vs `Replace*`.

## Consequences

- ✅ Misnamed routes, missing staging registrations, and broken composite target references fail immediately at startup.
- ✅ Captive dependency hazards in composite storage targets are prevented automatically.
- ✅ Integration tests override individual backends/scanners with one-line `Replace*` calls.
- ⚠️ Every new extension package must register through `IFileTransferBuilder` (and optionally also provide standalone `IServiceCollection` helpers for minimal hosts).
