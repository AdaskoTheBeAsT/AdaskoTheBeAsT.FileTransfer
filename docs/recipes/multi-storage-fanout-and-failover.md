# 🔀 Recipe: Multi-Storage Fan-Out, Write Policies & Failover Downloads

> **TL;DR:** Write every validated file to **multiple storage backends in parallel** (e.g. Azure Blob + S3, or Artifactory + NuGet), enforce `AllMustSucceed`, `PrimaryRequired`, or `Quorum` with automatic compensating rollback, stream **per-store AND aggregated-average progress**, and optionally enable **ordered failover downloads**.

## 🎯 When to use this recipe

- ✅ You need multi-region or cross-cloud durability (e.g. primary Azure Blob + DR S3 bucket).
- ✅ You want to publish the same validated artifact to both **JFrog Artifactory** and a **NuGet v3 mirror** in parallel.
- ✅ You need either **upload-only fan-out** (`UseUploadOnly`) OR **upload + automatic failover download** (`EnableFailoverDownload`).
- ✅ Your UI wants both **individual progress bars per target** and a **single combined average progress bar**.

## 📦 Packages needed

Built straight into core + DI — just add the Layer 0 `AdaskoTheBeAsT.Storage.*` packages for your member targets:

```powershell
dotnet add package AdaskoTheBeAsT.FileTransfer.DependencyInjection --version 1.0.0
dotnet add package AdaskoTheBeAsT.Storage.AzureBlob --version 1.0.0
dotnet add package AdaskoTheBeAsT.Storage.AwsS3 --version 1.0.0
```

## 🧭 Architecture Flow

```mermaid
flowchart LR
    Pipe["🛡️ Validated Staged File"] --> Views["⚡ Zero-Copy<br/>ConcurrentStreamViews"]
    Views --> T1["☁️ Target 1 (Primary)<br/>Azure Blob"]
    Views --> T2["🪣 Target 2 (Secondary)<br/>AWS S3"]
    Views --> T3["📦 Target 3 (Archive)<br/>Artifactory"]
    T1 & T2 & T3 --> Agg["📊 CompositeProgressAggregator<br/>(Per-Store + Avg Bytes)"]
    T1 & T2 & T3 --> Pol{"⚖️ Write Policy<br/>All / Primary / Quorum"}
    Pol -->|"✅ Met"| Rec["🧾 StorageReceipt<br/>(+ Per-Target Receipts)"]
    Pol -->|"❌ Not Met"| Roll["↩️ Compensating DeleteAsync<br/>on Confirmed Targets"]
```

## 🧩 Recipe 1: Parallel Multi-Cloud Upload + Automatic Failover Download

```csharp
using AdaskoTheBeAsT.FileTransfer;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Storage.AwsS3;
using AdaskoTheBeAsT.Storage.AzureBlob;
using Azure.Identity;

builder.Services.AddStorageAzureBlob(o =>
{
    o.StoreName = "azure-eu";
    o.ServiceUri = "https://euaccount.blob.core.windows.net";
    o.ContainerName = "uploads";
    o.Prefix = "uploads/";
    o.Credential = new DefaultAzureCredential();
});

builder.Services.AddStorageAwsS3(o =>
{
    o.StoreName = "s3-us";
    o.BucketName = "dr-uploads";
    o.Prefix = "uploads/";
    o.Region = "us-east-1";
});

builder.Services.AddFileTransfer(ft => ft
    .AddNamedStorageTarget("azure-eu")
    .AddNamedStorageTarget("s3-us")
    .AddCompositeTarget("multi-cloud", c => c
        .AddTarget("azure-eu", isPrimary: true)
        .AddTarget("s3-us")
        .UseParallelExecution()
        .UseAllMustSucceed() // Rolls back confirmed target if the other fails!
        .WithRollbackTimeout(TimeSpan.FromSeconds(15))
        .EnableFailoverDownload() // Default for AddCompositeTarget
        .ConfigureDownloadFailover(f => f
            .FailoverOn(DownloadError.Unavailable, DownloadError.NotFound)
            .FailoverOnUnexpectedException(true)
            .OnFailover(evt =>
                logger.LogWarning(evt.Exception, "Download failed on {Target}; failing over.", evt.TargetName)))));
```

Now point both upload and download endpoints at `"multi-cloud"`:

```csharp
app.MapValidatedUpload("/uploads", new UploadEndpointOptions
{
    SourceName = "stream",
    PipelineName = "documents",
    TargetName = "multi-cloud",
    AuthorizationPolicy = "write-uploads",
});
```

## 🧩 Recipe 2: Upload-Only Fan-Out (No Failover Download)

Need write-only fan-out (for example, pushing to an audit dropbox or upload-only mirror)? Use `AddCompositeUploadTarget(...)` or call `.UseUploadOnly()` on `AddCompositeTarget(...)`:

```csharp
ft.AddCompositeUploadTarget("fanout-write-only", c => c
    .AddTarget("azure-eu", isPrimary: true)
    .AddTarget("audit-sftp")
    .UseParallelExecution()
    .UsePrimaryRequired() // Upload succeeds as long as primary commits; audit failure is logged & recorded on receipt
    .OnTargetFailure(failure =>
        logger.LogWarning(failure.Exception, "Secondary target {Target} failed for {Key}",
            failure.TargetName, failure.File.Key)));
```

You can also mix read+write and write-only members inside `AddCompositeTarget` by calling `.AddUploadOnlyTarget("audit-sftp")` so it receives uploads but is excluded from download failover!

## ⚖️ Choosing a Write Policy (`UploadStorageWritePolicy`)

| Policy | Method | Succeeds when... | On failure |
| --- | --- | --- | --- |
| **`AllMustSucceed`** *(default)* | `.UseAllMustSucceed()` | **Every** member target confirms | Compensating `DeleteAsync` on confirmed targets |
| **`PrimaryRequired`** | `.UsePrimaryRequired()` | The **primary** target confirms (`isPrimary: true`, or first target) | Secondary failures are recorded in `StorageReceipt.Targets` (`Succeeded = false`) and passed to `OnTargetFailure`; primary failure rolls back secondaries |
| **`Quorum`** | `.UseQuorum(min)` | At least `min` targets confirm (default: strict majority `(N / 2) + 1`) | If quorum is missed, rolls back confirmed targets; if quorum is met, failed targets are recorded in `StorageReceipt.Targets` |

## 🧾 Cross-Provider Failover Downloads with `StorageReceipt.Targets`

Different backends assign different native IDs (for example, Artifactory assigns `"incoming/key"`, while NuGet assigns `"MyApp.Upload.key/1.0.0"`). Every composite upload preserves each backend's native receipt inside `StorageReceipt.Targets`!

Persist `receipt.Targets` alongside `receipt.Id` in your database, then pass them into `DownloadRequest` (or `OpenReadAsync(receipt, ...)`) so `CompositeDownloadStorage` automatically resolves each target's native ID and skips targets that failed during upload:

```csharp
var downloadStorage = sp.GetRequiredKeyedService<IDownloadStorage>("multi-cloud");

// Option A: Pass the composite StorageReceipt directly
await using var result = await downloadStorage.OpenReadAsync(
    storedReceipt,
    matchVersion: true,
    cancellationToken: ct);

Console.WriteLine($"Served by target: {result.TargetName}");

// Option B: Build DownloadRequest from persisted DB target receipts
await using var failoverResult = await downloadStorage.OpenReadAsync(
    new DownloadRequest(record.PrimaryStorageId)
    {
        Targets = record.PersistedTargetReceipts,
        MatchTargetVersion = true,
    },
    ct);
```

## 📊 Per-Store AND Aggregated-Average Progress

Composite uploads automatically report:
1. **Aggregated average bytes** across all member targets to standard `IProgress<long>` / `UploadProgress` (guaranteed monotonic!).
2. **Per-store progress + aggregated average** to `IUploadStorageProgress` and the unified `UploadStorageTargetProgress` event on SSE and SignalR (see [📡 Real-Time Progress Recipe](realtime-progress-signalr-and-frontends.md)).

[⬅️ Cookbook Index](README.md) · [Next: 🌊 Streaming Downloads & IDOR Protection ➡️](streaming-downloads-and-idor-protection.md)
