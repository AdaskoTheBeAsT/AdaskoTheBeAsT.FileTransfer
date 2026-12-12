# 🧪 Recipe: Non-Web Hosts, Custom Plugins & Integration Testing

> **TL;DR:** Use `UploadPipeline`, `IUploadStorage`, and `IDownloadStorage` cleanly inside background workers/CLIs (with zero ASP.NET Core dependency), build your own custom storage or detector plugins, and swap real external dependencies in tests using `Replace*`.

## 🎯 When to use this recipe

- ✅ You process files in a `BackgroundService`, Azure Function, Hangfire/Quartz job, or CLI without referencing ASP.NET Core.
- ✅ You want to integrate an in-house storage engine, proprietary MIME detector, or custom malware scanner.
- ✅ You are writing fast, deterministic integration tests with `WebApplicationFactory` and want to swap cloud/scanner dependencies cleanly.

## ⚙️ Recipe 1: Non-Web Worker Host (Zero ASP.NET Core Dependency)

Install only `AdaskoTheBeAsT.FileTransfer.DependencyInjection` plus your chosen detector, scanner, and storage packages:

```csharp
using AdaskoTheBeAsT.FileTransfer;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileScan.Engine.ClamAV;
using AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes;
using AdaskoTheBeAsT.FileTransfer.Scanner.FileScan;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddFileScanClamAvEngine(clam =>
{
    clam.Host = "127.0.0.1";
    clam.Port = 3310;
    clam.MaximumFileBytes = 50L * 1024 * 1024;
});

builder.Services.AddFileTransfer(ft => ft
    .AddStaging("worker", new UploadStagingOptions { Directory = "/var/app/staging" })
    .AddPipeline("ingest", p => p
        .UseStaging("worker")
        .AllowMimeTypes("application/pdf", "text/csv")
        .UseManagedCodeMimeTypesMimeDetector()
        .UseFileScanEngine(new FileScanEngineUploadScannerOptions
        {
            MaximumFileBytes = 50L * 1024 * 1024,
        }))
    .AddDirectoryTarget("archive", "/var/app/archive"));

var host = builder.Build();

// Resolve keyed services directly from DI:
var pipeline = host.Services.GetRequiredKeyedService<UploadPipeline>("ingest");
var uploadStorage = host.Services.GetRequiredKeyedService<IUploadStorage>("archive");
var downloadStorage = host.Services.GetRequiredKeyedService<IDownloadStorage>("archive");
```

## 🧩 Recipe 2: Writing a Custom Storage Target (`IUploadStorage` + `IDownloadStorage`)

Every custom target only needs to honor three rules:
1. **Create-only** using `file.Key` (never trust `file.Original.FileName` as a path).
2. Return `StorageReceipt` **only after confirmation**, and report intermediate bytes via `IProgress<long>`.
3. Implement best-effort `DeleteAsync(receipt, ct)` for rollback.

```csharp
public sealed class MyCustomUploadStorage(IMyStorageClient client) : IUploadStorage
{
    public Task<StorageReceipt> StoreAsync(ValidatedUpload file, Stream source, CancellationToken ct) =>
        StoreAsync(file, source, new Progress<long>(), ct);

    public async Task<StorageReceipt> StoreAsync(
        ValidatedUpload file, Stream source, IProgress<long> progress, CancellationToken ct)
    {
        var version = await client.PutCreateOnlyAsync(file.Key, file.MimeType, source, progress, ct);
        return new StorageReceipt(file.Key, version);
    }

    public Task DeleteAsync(StorageReceipt receipt, CancellationToken ct) =>
        client.DeleteIfVersionMatchesAsync(receipt.Id, receipt.Version, ct);
}
```

Register it with `AddTarget<MyCustomUploadStorage>("my-store")` (and `AddDownloadTarget<MyCustomDownloadStorage>("my-store")` for downloads)!

## 🧪 Recipe 3: Clean Integration Test Overrides with `Replace*`

`AddFileTransfer(...)` rejects duplicate registrations by default so typos fail fast at startup. In tests, call `Replace*` inside `ConfigureTestServices` to cleanly swap staging, pipelines, sources, or storage targets without touching `Program.cs`:

```csharp
using AdaskoTheBeAsT.FileTransfer;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;

builder.ConfigureServices(services =>
{
    services.AddFileTransfer(ft => ft
        .ReplaceStaging("shared", new UploadStagingOptions { Directory = tempStagingDir })
        .ReplacePipeline("documents", p => p
            .UseStaging("shared")
            .AllowMimeTypes("text/plain", "application/pdf", "image/png")
            .UseManagedCodeMimeTypesMimeDetector()
            .UseScanner(_ => new FakeCleanScanner()))
        .ReplaceTarget("disk", _ => new DirectoryUploadStorage(tempFinalDir))
        .ReplaceDownloadTarget("disk", _ => new DirectoryDownloadStorage(tempFinalDir)));
});
```

Available replacement hooks:
- `ReplaceStaging(...)`
- `ReplacePipeline(...)`
- `ReplaceSource(...)` *(via `.AspNetCore`)*
- `ReplaceTarget(...)` / `ReplaceDownloadTarget(...)`
- `ReplaceCompositeUploadTarget(...)` / `ReplaceCompositeDownloadTarget(...)` / `ReplaceCompositeTarget(...)`

## 🏃 Running the Repo's Own Test Suites

```powershell
# Fast offline run (all 27 unit suites + WireMock + ASP.NET Core / Tus / gRPC / HotChocolate integration suites):
$env:FILETRANSFER_SKIP_DOCKER_TESTS = "1"
dotnet test AdaskoTheBeAsT.FileTransfer.slnx -c Release

# Full run including Testcontainers (Azurite, MinIO, FakeGcs, OpenSSH, FTPS, Samba, WebDAV, ClamAV, YARA-X):
Remove-Item Env:FILETRANSFER_SKIP_DOCKER_TESTS -ErrorAction SilentlyContinue
dotnet test AdaskoTheBeAsT.FileTransfer.slnx -c Release
```

[⬅️ Cookbook Index](README.md) · [🏛️ Read the ADRs](../adr/README.md)
