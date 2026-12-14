# ☁️ Recipe: Cloud Object Storage (Azure Blob, S3 / R2 / MinIO, GCS)

> **TL;DR:** Store verified files in Azure Blob Storage, AWS S3 (or Cloudflare R2 / MinIO), or Google Cloud Storage with conditional no-overwrite creates, version/ETag rollback, and zero-buffer streaming downloads.

## 🎯 When to use this recipe

- ✅ You store large volumes of user files in cloud object storage.
- ✅ You want strict create-only uploads (`If-None-Match: *` / `ifGenerationMatch=0`) so no upload can silently clobber an existing object.
- ✅ You want byte-range streaming downloads (`206 Partial Content`) and conditional `If-Match` / `ETag` support out of the box.

## 📦 Pick Your Package(s)

Cloud storage providers ship in the standalone Layer 0 **`AdaskoTheBeAsT.Storage.*`** packages and bridge into `AddFileTransfer(...)` via `AddNamedStorageTarget`:

```powershell
# Pick only the cloud SDK(s) your app uses:
dotnet add package AdaskoTheBeAsT.Storage.AzureBlob --version 1.0.0
dotnet add package AdaskoTheBeAsT.Storage.AwsS3 --version 1.0.0
dotnet add package AdaskoTheBeAsT.Storage.GoogleCloud --version 1.0.0
```

## 🪣 Azure Blob Storage

```csharp
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Storage.AzureBlob;
using Azure.Identity;

var credential = new DefaultAzureCredential();

builder.Services.AddStorageAzureBlob(o =>
{
    o.StoreName = "blobs";
    o.ServiceUri = "https://myaccount.blob.core.windows.net";
    o.ContainerName = "uploads";
    o.Prefix = "incoming/";
    o.Credential = credential;
});

builder.Services.AddStorageAzureBlob(o =>
{
    o.StoreName = "replica";
    o.ServiceUri = "https://myreplica.blob.core.windows.net";
    o.ContainerName = "uploads";
    o.Prefix = "incoming/";
    o.Credential = credential;
});

builder.Services.AddFileTransfer(ft => ft
    // Bridges BOTH upload ("blobs") and download ("blobs"):
    .AddNamedStorageTarget("blobs")
    // Or split into write-only ingest & read-only replica:
    .AddNamedStorageTarget("ingest", storeName: "blobs", enableUpload: true, enableDownload: false)
    .AddNamedStorageTarget("replica", enableUpload: false, enableDownload: true));
```

- 🔒 **Create guard:** `If-None-Match: *` (`overwrite: false`) with detected MIME `Content-Type`.
- ⚡ **Extra capabilities:** Exposes `IServerSideCopyStorage` (zero-egress Mode 2A/2B promotion), `IObjectTagStorage`, and `IPresignedUploadStorage` (Mode 3 direct uploads).
- ↩️ **Rollback:** Conditional delete matched to the confirmed ETag.

## 🪣 AWS S3, Cloudflare R2 & MinIO

```csharp
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Storage.AwsS3;

builder.Services.AddStorageAwsS3(o =>
{
    o.StoreName = "s3";
    o.BucketName = "my-private-uploads";
    o.Prefix = "incoming/";
    // For native AWS S3, set Region (and omit ServiceUrl / ForcePathStyle to use the default AWS credential chain).
    // For Cloudflare R2 or MinIO, set ServiceUrl (and ForcePathStyle = true for MinIO):
    o.ServiceUrl = "https://<accountid>.r2.cloudflarestorage.com";
    o.ForcePathStyle = true;
});

builder.Services.AddFileTransfer(ft => ft
    .AddNamedStorageTarget("s3"));
```

- 🔒 **Create guard:** `If-None-Match: *` on both single `PutObject` and 8 MiB sequential multipart completion.
- ⚡ **Extra capabilities:** Exposes `IServerSideCopyStorage`, `IObjectTagStorage`, and `IPresignedUploadStorage`.
- ↩️ **Rollback:** ETag-matched delete + automatic `AbortMultipartUpload` on failure. Add a bucket lifecycle rule to clean up abandoned multipart uploads if a host crashes mid-write.
- 🧪 **Verify live endpoints:** See [Storage Provider Notes](../storage-providers.md#test-aws-s3-r2-and-minio-separately) and the `AdaskoTheBeAsT.Storage` repository to run S3/R2/MinIO contract checks.

## 🪣 Google Cloud Storage

```csharp
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Storage.GoogleCloud;

builder.Services.AddStorageGoogleCloud(o =>
{
    o.StoreName = "gcs";
    o.BucketName = "my-private-gcs-bucket";
    o.Prefix = "incoming/";
    // Uses Application Default Credentials unless CredentialsPath is specified.
});

builder.Services.AddFileTransfer(ft => ft
    .AddNamedStorageTarget("gcs"));
```

- 🔒 **Create guard:** `ifGenerationMatch=0` guarantees create-only semantics.
- 🌊 **Streaming download:** Backpressure-bounded `System.IO.Pipelines.Pipe` with byte ranges and generation `If-Match`.
- ↩️ **Rollback:** Generation-matched delete using `StorageReceipt.Version`.

## ⚠️ Security Tips

- Keep buckets/containers **private** (block public access) and grant the app identity least-privilege data-plane roles only.
- Combine two clouds (e.g. `AzureBlob` + `S3`) in parallel using the [🔀 Multi-Storage Recipe](multi-storage-fanout-and-failover.md) for cross-cloud durability!

[⬅️ Cookbook Index](README.md) · [Next: 📂 Cloud Drives & Collaboration ➡️](cloud-drives-and-collaboration.md)
