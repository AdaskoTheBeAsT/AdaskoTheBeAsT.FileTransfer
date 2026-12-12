# ☁️ Recipe: Cloud Object Storage (Azure Blob, S3 / R2 / MinIO, GCS)

> **TL;DR:** Store verified files in Azure Blob Storage, AWS S3 (or Cloudflare R2 / MinIO), or Google Cloud Storage with conditional no-overwrite creates, version/ETag rollback, and zero-buffer streaming downloads.

## 🎯 When to use this recipe

- ✅ You store large volumes of user files in cloud object storage.
- ✅ You want strict create-only uploads (`If-None-Match: *` / `ifGenerationMatch=0`) so no upload can silently clobber an existing object.
- ✅ You want byte-range streaming downloads (`206 Partial Content`) and conditional `If-Match` / `ETag` support out of the box.

## 📦 Pick Your Package(s)

```powershell
# Pick only the cloud SDK(s) your app uses:
dotnet add package AdaskoTheBeAsT.FileTransfer.Storage.AzureBlob --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Storage.S3 --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Storage.GoogleCloud --version 1.0.0
```

## 🪣 Azure Blob Storage

```csharp
using AdaskoTheBeAsT.FileTransfer.Storage.AzureBlob;
using Azure.Identity;
using Azure.Storage.Blobs;

var container = new BlobContainerClient(
    new Uri("https://myaccount.blob.core.windows.net/uploads"),
    new DefaultAzureCredential());

builder.Services.AddFileTransfer(ft => ft
    // Registers BOTH upload ("blobs") and download ("blobs"):
    .AddAzureBlobTarget("blobs", container, prefix: "incoming/")
    // Or split into write-only ingest & read-only replica:
    .AddAzureBlobUploadTarget("ingest", container, prefix: "incoming/")
    .AddAzureBlobDownloadTarget("replica", replicaContainer, prefix: "incoming/"));
```

- 🔒 **Create guard:** `If-None-Match: *` (`overwrite: false`) with detected MIME `Content-Type`.
- ↩️ **Rollback:** Conditional delete matched to the confirmed ETag.

## 🪣 AWS S3, Cloudflare R2 & MinIO

```csharp
using AdaskoTheBeAsT.FileTransfer.Storage.S3;
using Amazon.S3;

// Register IAmazonS3 as usual (AWS SDK default credentials, R2 endpoint, or MinIO):
builder.Services.AddSingleton<IAmazonS3>(_ => new AmazonS3Client(
    new AmazonS3Config
    {
        ServiceURL = "https://<accountid>.r2.cloudflarestorage.com", // Omit for native AWS S3
        ForcePathStyle = true, // Required for MinIO
    }));

builder.Services.AddFileTransfer(ft => ft
    .AddS3Target("s3", bucket: "my-private-uploads", prefix: "incoming/"));
```

- 🔒 **Create guard:** `If-None-Match: *` on both single `PutObject` and 8 MiB sequential multipart completion.
- ↩️ **Rollback:** ETag-matched delete + automatic `AbortMultipartUpload` on failure. Add a bucket lifecycle rule to clean up abandoned multipart uploads if a host crashes mid-write.
- 🧪 **Verify live endpoints:** See [Storage Provider Notes](../storage-providers.md#test-aws-s3-r2-and-minio-separately) to run the `Category=LiveS3` contract suite independently against AWS S3, R2, and MinIO.

## 🪣 Google Cloud Storage

```csharp
using AdaskoTheBeAsT.FileTransfer.Storage.GoogleCloud;
using Google.Cloud.Storage.V1;

builder.Services.AddSingleton(_ => StorageClient.Create());

builder.Services.AddFileTransfer(ft => ft
    .AddGoogleCloudTarget("gcs", bucket: "my-private-gcs-bucket", prefix: "incoming/"));
```

- 🔒 **Create guard:** `ifGenerationMatch=0` guarantees create-only semantics.
- 🌊 **Streaming download:** Backpressure-bounded `System.IO.Pipelines.Pipe` with byte ranges and generation `If-Match`.
- ↩️ **Rollback:** Generation-matched delete using `StorageReceipt.Version`.

## ⚠️ Security Tips

- Keep buckets/containers **private** (block public access) and grant the app identity least-privilege data-plane roles only.
- Combine two clouds (e.g. `AzureBlob` + `S3`) in parallel using the [🔀 Multi-Storage Recipe](multi-storage-fanout-and-failover.md) for cross-cloud durability!

[⬅️ Cookbook Index](README.md) · [Next: 📂 Cloud Drives & Collaboration ➡️](cloud-drives-and-collaboration.md)
