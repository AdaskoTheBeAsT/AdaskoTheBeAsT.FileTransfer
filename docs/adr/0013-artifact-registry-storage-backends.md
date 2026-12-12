# 0013: Artifact registry storage backends (JFrog Artifactory & NuGet v3 feeds)

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

Many .NET engineering platforms publish validated binaries, packages, or compliance-scanned files not to consumer cloud drives, but to enterprise artifact registries — specifically **JFrog Artifactory** and **NuGet v3 feeds** (BaGet, Azure Artifacts, GitHub Packages, Artifactory NuGet, NuGet.org). Standard HTTP `PUT` alone is insufficient: Artifactory expects checksum headers and matrix properties, while NuGet v3 requires service-index resource discovery, strict `.nupkg`/`.nuspec` structure, and safe XML parsing.

## Decision

1. **`AdaskoTheBeAsT.FileTransfer.Storage.Artifactory`**:
   - Uses Artifactory REST deploy (`PUT /{repo}/{prefix}/{key};prop=val`), `GET` streaming download with `Range` and `If-Match`/`ETag`, and `DELETE`.
   - Enforces create-only semantics via pre-upload `HEAD` check (`PreventOverwrite = true` by default).
   - Computes streaming `SHA-256` and sends `X-Checksum-Sha256` (`IncludeSha256Checksum = true` by default) so Artifactory validates payload integrity on receipt.
   - Attaches validated MIME type as matrix property `upload.mime-type` plus optional custom `Properties`.
   - Supports `ArtifactoryAuthentication.AccessToken` (Bearer), `ApiKey` (`X-JFrog-Art-Api`), and `Basic`.
2. **`AdaskoTheBeAsT.FileTransfer.Storage.NuGet`**:
   - Resolves `PackagePublish/2.0.0` (push/delete) and `PackageBaseAddress/3.0.0` (flat-container download) dynamically from `ServiceIndexUri` (`NuGetEndpointResolver`), with optional explicit `PublishEndpointUri` / `PackageBaseAddressUri` overrides.
   - Supports two explicit modes (`NuGetPackageMode`):
     - **`NativeNupkg`** *(default)*: Validates and inspects the uploaded `.nupkg`'s `.nuspec` manifest using XXE-hardened XML parsing (`DtdProcessing.Prohibit`, `XmlResolver = null`, bounded entry size), pushes verbatim via `PUT` multipart, and returns `"{id}/{version}"` as `StorageReceipt.Id`.
     - **`WrapContent`**: Deterministically wraps arbitrary validated files into a `.nupkg` (`{PackageIdPrefix}.{key}` / `WrappedPackageVersion`, payload stored at `content/payload.bin`), and transparently unwraps the original file payload (supporting `Range` slicing!) when `UnwrapWrappedContent = true`.
   - Supports `NuGetAuthentication.ApiKey` (`X-NuGet-ApiKey`), `Bearer`, `Basic`, and `Combine(...)`.

## Alternatives Considered

1. **Take a heavy dependency on `NuGet.Protocol` SDK**: Pulls in dozens of transitive NuGet client assemblies and complicates redirect/auth/streaming control. Direct v3 HTTP (`PackagePublish/2.0.0` + `PackageBaseAddress/3.0.0`) with `System.IO.Compression.ZipArchive` keeps zero external package bloat and full security control.
2. **Support only `.nupkg` files in `Storage.NuGet`**: Prevents using NuGet feeds as generic mirror targets in `CompositeUploadStorage` alongside Artifactory/S3/AzureBlob. Supporting both `NativeNupkg` and `WrapContent` unlocks both real package publishing and arbitrary-file mirroring cleanly.

## Consequences

- ✅ Zero heavy third-party SDK dependencies in both `Storage.Artifactory` and `Storage.NuGet`.
- ✅ Safe against XXE and ZIP-bomb `.nuspec` attacks.
- ✅ Composes seamlessly with `CompositeUploadStorage` + `CompositeDownloadStorage` (e.g., parallel Artifactory + NuGet upload with automatic failover download).
