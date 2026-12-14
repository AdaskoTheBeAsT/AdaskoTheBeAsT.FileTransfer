# 🌊 Recipe: Zero-Buffer Streaming Downloads, Byte Ranges & IDOR Protection

> **TL;DR:** Stream files straight from any of the 16 storage backends to HTTP or application consumers with zero full-file buffering, full RFC 9110 `Range` / `ETag` / `304` / `HEAD` semantics, hardened security headers, and mandatory ownership checks to prevent IDOR.

## 🎯 When to use this recipe

- ✅ You want authenticated download endpoints that stream gigabyte files without buffering them in RAM or disk.
- ✅ Your clients need resumable downloads (`Range` / `206 Partial Content`), browser caching (`If-None-Match` -> `304`), or optimistic concurrency (`If-Match` -> `412`).
- ✅ You want to prevent IDOR (Insecure Direct Object Reference) attacks by mapping route IDs through your own database authorization check before touching storage.

## 📦 Packages needed

```powershell
dotnet add package AdaskoTheBeAsT.FileTransfer.AspNetCore --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.DependencyInjection --version 1.0.0
# Plus any Layer 0 storage backend(s) you use (local disk is built into core):
dotnet add package AdaskoTheBeAsT.Storage.AzureBlob --version 1.0.0
```

## 🧩 Step 1: Register Upload & Download Targets (Shared or Split!)

```csharp
using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Storage.AzureBlob;
using Azure.Identity;

builder.Services.AddAuthorizationBuilder()
    .AddPolicy("read-uploads", policy => policy.RequireClaim("permission", "files.read"));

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
    o.StoreName = "archive-read";
    o.ServiceUri = "https://myreplica.blob.core.windows.net";
    o.ContainerName = "uploads";
    o.Prefix = "incoming/";
    o.Credential = credential;
});

builder.Services.AddFileTransfer(ft => ft
    .AddAspNetCoreEndpoints()
    // Option A: Bridge both upload & download under one target name
    .AddNamedStorageTarget("blobs")
    // Option B: Separate write-only ingest and read-only replica
    .AddNamedStorageTarget("ingest", storeName: "blobs", enableUpload: true, enableDownload: false)
    .AddNamedStorageTarget("archive-read", enableUpload: false, enableDownload: true));
```

## 🔐 Step 2: Map `MapFileDownload` with Mandatory `ResolveFileAsync`

Never accept raw storage paths from the URL! Use `ResolveFileAsync` to resolve an opaque application ID to a verified `StorageReceipt.Id` only after checking tenant/user ownership:

```csharp
using System.Security.Claims;
using AdaskoTheBeAsT.FileTransfer.AspNetCore;

app.MapFileDownload("/files/{id}", new DownloadEndpointOptions
{
    TargetName = "archive-read",
    AuthorizationPolicy = "read-uploads",
    ResolveFileAsync = async (httpContext, routeId, ct) =>
    {
        var userId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var record = await fileRepository.FindAsync(routeId, ct);
        if (record is null)
        {
            return DownloadResolution.NotFound();
        }

        if (!string.Equals(record.OwnerId, userId, StringComparison.Ordinal))
        {
            return DownloadResolution.Forbid();
        }

        return DownloadResolution.Allow(
            id: record.StorageId,
            fileName: record.OriginalFileName,
            contentType: record.DetectedMimeType);
    },
});
```

## 🛡️ Hardened Default Response Headers

Every response written by `MapFileDownload` or `IHttpDownloadExecutor` includes:

| Header | Default value | Why it's there |
| --- | --- | --- |
| `X-Content-Type-Options` | `nosniff` | Stops browsers from MIME-sniffing active HTML/JS content |
| `Content-Disposition` | `attachment; filename="..."; filename*=UTF-8''...` | Prevents inline script execution; sanitizes CR/LF/header injection |
| `Cache-Control` | `private, no-store` | Prevents shared proxies/CDNs from caching private user files |
| `Accept-Ranges` | `bytes` (when backend supports ranges) | Enables resumable download managers and media seeking |
| `ETag` / `Last-Modified` | From storage metadata | Powers `304 Not Modified`, `If-Range`, and `If-Match` |

> 💡 Want to render vetted PDFs or PNGs inline? Pass `inline: true` to `DownloadResolution.Allow(...)` **only** for safe, server-verified MIME types (never for HTML/SVG!).

## 🚦 Supported RFC 9110 Behaviors

- **`HEAD /files/{id}`**: Returns headers, `Content-Length`, and `ETag` without streaming body bytes.
- **`Range: bytes=0-65535`**: Streams `206 Partial Content` with `Content-Range: bytes 0-65535/total`.
- **`If-None-Match: "<etag>"`**: Short-circuits with `304 Not Modified` (zero bytes transferred).
- **`If-Match: "<etag>"`**: Returns `412 Precondition Failed` if the stored file version changed.
- **`If-Range: "<etag>"`**: Falls back cleanly to `200 OK` full download if the ETag changed.
- **Out-of-bounds `Range`**: Returns `416 Range Not Satisfiable` with `Content-Range: bytes */total`.

## 🧩 Direct Programmatic Downloads (`IDownloadStorage`)

Need to stream a file inside a background worker or service without ASP.NET Core?

```csharp
var storage = serviceProvider.GetRequiredKeyedService<IDownloadStorage>("archive-read");

// Stream directly into any destination stream with byte progress:
var metadata = await storage.DownloadToAsync(
    new DownloadRequest(record.StorageId, Range: new DownloadRange(0, 1024 * 1024 - 1), IfMatch: record.Version),
    destinationStream,
    progress: new Progress<long>(bytes => Console.WriteLine($"Downloaded {bytes} bytes")),
    cancellationToken: ct);

// Or consume the live stream yourself (always use await using!):
await using var result = await storage.OpenReadAsync(new DownloadRequest(record.StorageId), ct);
await result.Content.CopyToAsync(destinationStream, ct);
```

[⬅️ Cookbook Index](README.md) · [Next: 📡 Real-Time Progress (SignalR, Angular & React) ➡️](realtime-progress-signalr-and-frontends.md)
