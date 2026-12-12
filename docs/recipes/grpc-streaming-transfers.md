# ⚡ Recipe: High-Throughput gRPC Streaming Uploads & Downloads

> **TL;DR:** Stream uploads and downloads over HTTP/2 with built-in bidirectional progress reporting, zero full-file buffering, and structured `upload-error` / `download-error` gRPC trailers — using either the turnkey `FileTransferUpload` proto service or your own `.proto` contract.

## 🎯 When to use this recipe

- ✅ You are transferring files between microservices, CLI tools, or desktop/mobile apps over HTTP/2.
- ✅ You want live bidirectional upload progress frames without setting up a separate SignalR hub.
- ✅ You want zero-buffer server-streaming downloads with byte-range and `If-Match` ETag validation.

## 📦 Packages needed

```powershell
dotnet add package AdaskoTheBeAsT.FileTransfer.Source.Grpc --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.DependencyInjection --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Scanner.FileScan --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileScan.Engine.ClamAV --version 1.0.0
```

## 🧩 Option A: Turnkey `FileTransferUpload` gRPC Service

Register the built-in `adaskothebeast.filetransfer.v1.FileTransferUpload` service — it exposes `Upload` (client-streaming), `UploadWithProgress` (bidirectional streaming), and `Download` (server-streaming):

```csharp
using AdaskoTheBeAsT.FileTransfer;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileScan.Engine.ClamAV;
using AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes;
using AdaskoTheBeAsT.FileTransfer.Scanner.FileScan;
using AdaskoTheBeAsT.FileTransfer.Source.Grpc;

builder.Services.AddGrpc();
builder.Services.AddFileScanClamAvEngine(clam =>
{
    clam.Host = "127.0.0.1";
    clam.Port = 3310;
    clam.MaximumFileBytes = 100L * 1024 * 1024;
});

builder.Services.AddFileTransfer(ft => ft
    .AddStaging("shared", new UploadStagingOptions
    {
        Directory = Path.Combine(dataRoot, "staging"),
    })
    .AddGrpcUploadService(o =>
    {
        o.PipelineName = "documents";
        o.TargetName = "disk";
        o.DownloadTargetName = "disk"; // Enables the Download RPC too!
        o.AuthorizationPolicy = "write-uploads";
    })
    .AddPipeline("documents", p => p
        .UseStaging("shared")
        .AllowMimeTypes("application/pdf", "image/png")
        .UseManagedCodeMimeTypesMimeDetector()
        .UseFileScanEngine(new FileScanEngineUploadScannerOptions
        {
            MaximumFileBytes = 100L * 1024 * 1024,
        }))
    .AddDirectoryTarget("disk", Path.Combine(dataRoot, "final")));

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapGrpcValidatedUpload();
app.Run();
```

### 📤 Bidirectional Upload Client with Live Progress

```csharp
using AdaskoTheBeAsT.FileTransfer.Source.Grpc.V1;
using Google.Protobuf;
using Grpc.Core;

using var call = client.UploadWithProgress(headers);

// Listen for server progress & final completion frame concurrently
var readerTask = Task.Run(async () =>
{
    await foreach (var evt in call.ResponseStream.ReadAllAsync(ct))
    {
        if (evt.Result is not null)
        {
            Console.WriteLine($"Stored ID: {evt.Result.Files[0].StorageId}");
        }
        else if (evt.HasPercentage)
        {
            Console.WriteLine($"[{evt.Stage}] {evt.Percentage}%");
        }
        else
        {
            Console.WriteLine($"[{evt.Stage}]");
        }
    }
}, ct);

// Send metadata header frame, 64 KiB binary chunks, and end-of-file marker
await using var file = File.OpenRead("contract.pdf");
await call.RequestStream.WriteAsync(new UploadChunkRequest
{
    Header = new UploadFileHeader
    {
        FieldName = "file",
        FileName = "contract.pdf",
        DeclaredLength = file.Length,
    },
}, ct);

var buffer = new byte[64 * 1024];
int read;
while ((read = await file.ReadAsync(buffer, ct)) > 0)
{
    await call.RequestStream.WriteAsync(new UploadChunkRequest
    {
        Data = ByteString.CopyFrom(buffer, 0, read),
    }, ct);
}

await call.RequestStream.WriteAsync(new UploadChunkRequest { EndFile = new UploadFileEnd() }, ct);
await call.RequestStream.CompleteAsync();
await readerTask;
```

### 📥 Server-Streaming Download Client (with Byte Range + `If-Match`)

```csharp
using var download = client.Download(new DownloadFileRequest
{
    StorageId = receiptId,
    HasRange = true,
    RangeFrom = 0,
    HasRangeTo = true,
    RangeTo = 65_535, // First 64 KiB
    IfMatch = receiptVersion,
}, headers);

await foreach (var frame in download.ResponseStream.ReadAllAsync(ct))
{
    if (frame.PayloadCase == DownloadChunkResponse.PayloadOneofCase.Metadata)
    {
        Console.WriteLine($"Length={frame.Metadata.Length}, ETag={frame.Metadata.Version}");
    }
    else if (frame.PayloadCase == DownloadChunkResponse.PayloadOneofCase.Data)
    {
        await outputStream.WriteAsync(frame.Data.Memory, ct);
    }
}
```

## 🧩 Option B: Bring Your Own `.proto` Contract

Already have your own gRPC service? Call `.AddGrpcUploads()` instead of `.AddGrpcUploadService(...)`, and inject `IGrpcUploadExecutor` or `IGrpcDownloadExecutor` into your custom service! You get the exact same staging, MIME/malware validation, status mapping, and zero-buffer download streaming without exposing the built-in proto.

## 🚦 Error Mapping & Trailers

| Domain error | gRPC `StatusCode` | Trailer key / value |
| --- | --- | --- |
| `UploadError.InvalidUpload` | `InvalidArgument` | `upload-error: InvalidUpload` |
| `UploadError.TooLarge` | `ResourceExhausted` | `upload-error: TooLarge` |
| `UploadError.MimeNotAllowed` / `Malware` / `ScanIncomplete` | `FailedPrecondition` | `upload-error: <Code>` |
| `UploadError.ScannerUnavailable` / `Busy` | `Unavailable` | `upload-error: <Code>` |
| `DownloadError.NotFound` | `NotFound` | `download-error: NotFound` |
| `DownloadError.PreconditionFailed` | `FailedPrecondition` | `download-error: PreconditionFailed` |
| `DownloadError.RangeNotSatisfiable` | `OutOfRange` | `download-error: RangeNotSatisfiable` |

[⬅️ Cookbook Index](README.md) · [Next: 🔮 GraphQL HotChocolate Uploads ➡️](graphql-hotchocolate-uploads.md)
