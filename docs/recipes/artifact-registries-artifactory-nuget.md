# 📦 Recipe: Artifact Registries (JFrog Artifactory & NuGet v3 Feeds)

> **TL;DR:** Publish validated artifacts to **JFrog Artifactory** (with streaming SHA-256 verification and matrix properties) or any **NuGet v3 feed** (BaGet, Azure Artifacts, GitHub Packages, Artifactory NuGet) — either pushing native `.nupkg` files or transparently wrapping arbitrary uploads!

## 🎯 When to use this recipe

- ✅ You distribute build artifacts, firmware, or signed files through **JFrog Artifactory** Generic (or custom) repositories.
- ✅ You want to scan and validate `.nupkg` packages (MIME + ClamAV / YARA-X) before publishing to a private **NuGet v3 feed**.
- ✅ You want to mirror arbitrary files into an internal NuGet feed using `NuGetPackageMode.WrapContent` and transparently unwrap them on download.

## 📦 Packages needed

```powershell
dotnet add package AdaskoTheBeAsT.FileTransfer.Storage.Artifactory --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Storage.NuGet --version 1.0.0
```

## 🐸 Recipe 1: JFrog Artifactory

```csharp
using AdaskoTheBeAsT.FileTransfer.Storage.Artifactory;

builder.Services.AddFileTransfer(ft => ft
    .AddArtifactoryTarget("jfrog", new ArtifactoryStorageOptions
    {
        BaseUri = new Uri("https://company.jfrog.io/artifactory/"),
        Repository = "uploads-generic-local",
        Prefix = "incoming",
        // Choose AccessToken (Bearer), ApiKey (X-JFrog-Art-Api), or Basic:
        AuthenticateAsync = ArtifactoryAuthentication.AccessToken(jfrogToken),
        IncludeSha256Checksum = true,   // Streams SHA-256 in X-Checksum-Sha256
        PreventOverwrite = true,        // Issues HEAD check before PUT
        IncludeMimeTypeProperty = true, // Attaches ;upload.mime-type=...
        Properties = new Dictionary<string, string>
        {
            ["scan.engine"] = "clamav+yarax",
            ["env"] = "production",
        },
    }));
```

### ✨ Artifactory Highlights
- 🔒 **Create-only guard:** With `PreventOverwrite = true` (default), issues `HEAD` before `PUT` and fails if the artifact already exists.
- 🔐 **Integrity check:** Streams SHA-256 and sends `X-Checksum-Sha256` so Artifactory rejects corrupted uploads on deploy.
- 🏷️ **Matrix properties:** Automatically encodes `upload.mime-type` plus any custom `Properties` into `;key=value` matrix parameters.
- 🌊 **Streaming download:** Supports `Range` (`206`), `If-Match` / `ETag` (falling back to `X-Checksum-Sha256`), and zero-buffer streaming.

## 📦 Recipe 2: NuGet v3 Feed (`NativeNupkg` Mode — Default)

Push validated `.nupkg` files to any NuGet v3 server (BaGet, Azure Artifacts, GitHub Packages, Artifactory, NuGet.org):

```csharp
using AdaskoTheBeAsT.FileTransfer.Storage.NuGet;

builder.Services.AddFileTransfer(ft => ft
    .AddPipeline("packages", p => p
        .UseStaging("shared")
        .AllowMimeTypes("application/zip")
        .UseManagedCodeMimeTypesMimeDetector()
        .UseFileScanEngine(/* ... */))
    .AddNuGetTarget("nuget-private", new NuGetStorageOptions
    {
        // Auto-discovers PackagePublish/2.0.0 and PackageBaseAddress/3.0.0:
        ServiceIndexUri = new Uri("https://packages.example.com/v3/index.json"),
        PackageMode = NuGetPackageMode.NativeNupkg,
        // Supports ApiKey (X-NuGet-ApiKey), Bearer, Basic, or NuGetAuthentication.Combine(...):
        AuthenticateAsync = NuGetAuthentication.ApiKey(nugetApiKey),
    }));
```

- 🛡️ **XXE-safe `.nuspec` inspection:** Reads package `<id>` and `<version>` directly from the `.nupkg` archive with DTD processing prohibited and strict XML size bounds.
- 🔒 **Create-only semantics:** NuGet feeds return `409 Conflict` when a package ID + version already exists (never silently overwritten).
- 🔑 **Receipt format:** `StorageReceipt.Id` is `"{packageId}/{version}"` so `NuGetDownloadStorage` and `DeleteAsync` work seamlessly.

## 📦 Recipe 3: NuGet v3 Feed (`WrapContent` Mode — Arbitrary Files!)

Need to store arbitrary PDFs, images, or binaries in a NuGet feed? Set `PackageMode = NuGetPackageMode.WrapContent`:

```csharp
.AddNuGetTarget("nuget-blob-mirror", new NuGetStorageOptions
{
    ServiceIndexUri = new Uri("https://packages.example.com/v3/index.json"),
    PackageMode = NuGetPackageMode.WrapContent,
    PackageIdPrefix = "MyApp.Upload",
    WrappedPackageVersion = "1.0.0",
    UnwrapWrappedContent = true, // Downloads transparently extract & stream the original file (even with byte Range!)
    AuthenticateAsync = NuGetAuthentication.Combine(
        NuGetAuthentication.Bearer(entraToken),
        NuGetAuthentication.ApiKey(nugetApiKey)),
})
```

- 📦 **On upload:** Wraps the validated file into a deterministic `.nupkg` (`content/payload.bin` + `.nuspec`) under `{PackageIdPrefix}.{serverKey}` version `1.0.0`.
- 🌊 **On download:** When `UnwrapWrappedContent = true` (default), transparently extracts and streams the original payload — including RFC 9110 `Range` slicing!

> 💡 **Explicit endpoints:** If your feed uses custom push/download URLs without a service index, set `PublishEndpointUri` and `PackageBaseAddressUri` directly instead of `ServiceIndexUri`.

[⬅️ Cookbook Index](README.md) · [Next: 🔀 Multi-Storage Fan-Out & Failover ➡️](multi-storage-fanout-and-failover.md)
