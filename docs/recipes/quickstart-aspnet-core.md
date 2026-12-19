# 🚀 Recipe: ASP.NET Core Quick Start (Buffered & Streaming Multipart)

> **TL;DR:** Add zero-trust file uploads to any ASP.NET Core app in 5 minutes with private staging, content-based MIME checks, ClamAV scanning, and both buffered (`IFormFile`) and streaming (`MultipartReader`) endpoints.

## 🎯 When to use this recipe

- ✅ You are building an ASP.NET Core Minimal API or MVC app.
- ✅ You want **buffered form uploads** for small forms (default `32 MiB` / file, `64 MiB` / batch) and/or **streaming multipart uploads** for large files (up to `2 GiB`).
- ✅ You want one shared validation pipeline reused across every endpoint.

## 📦 Packages needed

```powershell
dotnet add package AdaskoTheBeAsT.FileTransfer.AspNetCore --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.DependencyInjection --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Source.Multipart --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Detector.Libmagic --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Scanner.FileScan --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileScan.Engine.ClamAV --version 1.0.0
```

> 💡 **Tip:** Prefer zero native dependencies? Swap `Detector.Libmagic` for `Detector.ManagedCodeMimeTypes` or `Detector.FileSignatures` — see [🔬 MIME Detection Recipe](mime-detection-and-extension-validation.md).

## 🐳 Step 1: Start a local ClamAV daemon

```powershell
docker run --rm --name uploads-clamd -p 127.0.0.1:3310:3310 clamav/clamav:1.4
```

Wait ~30–60 seconds for ClamAV to finish loading signatures on first boot. Never expose port `3310` to public networks in production.

## 🧩 Step 2: Wire `AddFileTransfer` and map endpoints

```csharp
using AdaskoTheBeAsT.FileTransfer;
using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileScan.Engine.ClamAV;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using AdaskoTheBeAsT.FileTransfer.Scanner.FileScan;
using AdaskoTheBeAsT.FileTransfer.Source.Multipart;

var dataRoot = builder.Configuration["Uploads:DataRoot"]
    ?? throw new InvalidOperationException("Set Uploads:DataRoot to a private directory outside wwwroot.");

builder.Services.AddAuthorizationBuilder()
    .AddPolicy("write-uploads", policy => policy.RequireClaim("permission", "files.write"));

builder.Services.AddFileScanClamAvEngine(clam =>
{
    clam.Host = builder.Configuration["Uploads:ClamAvHost"] ?? "127.0.0.1";
    clam.Port = builder.Configuration.GetValue("Uploads:ClamAvPort", 3310);
    clam.MaximumFileBytes = 25L * 1024 * 1024;
});

builder.Services.AddFileTransfer(ft => ft
    .AddAspNetCoreEndpoints()
    .AddStaging("shared", new UploadStagingOptions
    {
        Directory = Path.Combine(dataRoot, "staging"),
        ByteBudget = 10L * 1024 * 1024 * 1024, // 10 GiB concurrent reservation cap
        MaxConcurrent = 4,
    })
    .AddBufferedFormSource("form")
    .AddStreamingMultipartSource("stream")
    .AddPipeline("documents", p => p
        .UseStaging("shared")
        .AllowMimeTypes("text/plain", "application/pdf", "image/png")
        .RequireMimeExtensionMatch()
        .UseLibmagicMimeDetector()
        .UseFileScanEngine(new FileScanEngineUploadScannerOptions
        {
            MaximumFileBytes = 25L * 1024 * 1024,
        }))
    .AddDirectoryTarget("disk", Path.Combine(dataRoot, "final")));

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

var limits = new UploadLimits
{
    MaxFileBytes = 25L * 1024 * 1024,
    MaxBatchBytes = 64L * 1024 * 1024,
    MaxFiles = 10,
};

// Optional live progress endpoints (install Notification.Sse and/or Notification.SignalR):
// app.MapSseUploadNotifications("/events/uploads", "write-uploads").DisableRequestTimeout();
// app.MapSignalRUploadNotifications("/hubs/uploads").DisableRequestTimeout();

app.MapValidatedUpload("/uploads/form", new UploadEndpointOptions
{
    SourceName = "form",
    PipelineName = "documents",
    TargetName = "disk",
    AuthorizationPolicy = "write-uploads",
    Limits = limits,
});

app.MapValidatedUpload("/uploads/stream", new UploadEndpointOptions
{
    SourceName = "stream",
    PipelineName = "documents",
    TargetName = "disk",
    AuthorizationPolicy = "write-uploads",
    Limits = limits,
});

app.Run();
```

## 📤 Step 3: Send your first upload

```powershell
$uploadId = [guid]::NewGuid().ToString("D")
curl.exe --fail-with-body `
  -H "Authorization: Bearer $token" `
  -H "X-Upload-Id: $uploadId" `
  -F "files=@report.pdf" `
  -F "category=finance" `
  "https://localhost:5001/uploads/stream"
```

### 📊 Optional: Streaming file-size manifest (`X-Upload-Manifest: 1`)

Want accurate per-file byte progress during streaming multipart reception? Send header `X-Upload-Manifest: 1` and place a form field named `__uploadFileSizes` **first** in the multipart body with a JSON array of exact byte lengths in file order:

```powershell
$size = (Get-Item "report.pdf").Length
curl.exe --fail-with-body `
  -H "Authorization: Bearer $token" `
  -H "X-Upload-Id: $([guid]::NewGuid().ToString('D'))" `
  -H "X-Upload-Manifest: 1" `
  -F "__uploadFileSizes=[$size]" `
  -F "files=@report.pdf" `
  "https://localhost:5001/uploads/stream"
```

> 🛡️ The manifest is never trusted blindly — actual bytes read still enforce `UploadLimits`, and any length mismatch rejects the batch before scanning or final storage.

## 🛠️ Using `IHttpUploadExecutor` in MVC Controllers or Custom Endpoints

Prefer writing your own controller action so you can save database metadata in the same request? Inject `IHttpUploadExecutor` directly and pass `UploadExecutionOptions`:

```csharp
[ApiController]
[Route("api/invoices")]
[Authorize(Policy = "write-uploads")]
public sealed class InvoicesController(IHttpUploadExecutor uploadExecutor, InvoiceRepository repo) : ControllerBase
{
    [HttpPost]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> UploadAsync(CancellationToken ct)
    {
        try
        {
            var result = await uploadExecutor.ExecuteAsync(
                HttpContext,
                new UploadExecutionOptions
                {
                    SourceName = "stream",
                    PipelineName = "documents",
                    TargetName = "disk",
                },
                cancellationToken: ct);

            // Persist result.Files[*].Storage.Id in your DB (never trust Original.FileName as a path!)
            await repo.RecordUploadsAsync(User, result, ct);
            return Ok(result);
        }
        catch (UploadRejectedException ex)
        {
            var status = ex.Error switch
            {
                UploadError.UnsupportedMediaType or UploadError.MimeNotAllowed => StatusCodes.Status415UnsupportedMediaType,
                UploadError.TooLarge => StatusCodes.Status413PayloadTooLarge,
                UploadError.Malware or UploadError.ScanIncomplete => StatusCodes.Status422UnprocessableEntity,
                UploadError.ScannerUnavailable or UploadError.Busy => StatusCodes.Status503ServiceUnavailable,
                _ => StatusCodes.Status400BadRequest,
            };

            return StatusCode(status, new { error = ex.Error.ToString(), message = ex.Message });
        }
    }
}
```

## 🚦 HTTP Status Code Cheat Sheet

| Status | Meaning | Typical `error` code |
| --- | --- | --- |
| `200 OK` | Every file passed MIME + scan and was confirmed by storage | — |
| `400 Bad Request` | Invalid `X-Upload-Id`, bad manifest, or malformed multipart | `InvalidUpload` |
| `401` / `403` | Missing auth or failed authorization policy | — |
| `413 Payload Too Large` | File, batch, request, or Kestrel/reverse-proxy cap exceeded | `TooLarge` |
| `415 Unsupported Media Type` | Wrong request `Content-Type`, disallowed MIME, or mismatched extension | `UnsupportedMediaType` / `MimeNotAllowed` |
| `422 Unprocessable Content` | Malware detected or scanner could not finish inspecting the file | `Malware` / `ScanIncomplete` |
| `503 Service Unavailable` | Scanner unreachable or staging `ByteBudget` / `MaxConcurrent` full | `ScannerUnavailable` / `Busy` |

## ⚠️ Common Gotchas

- **Don't touch `Request.Form` in middleware** before `MapValidatedUpload` — reading the form early breaks streaming multipart ingestion.
- **Keep `Uploads:DataRoot` outside `wwwroot`** so staged or local files are never served statically by accident.
- **Always persist `storage.id`** (and `storage.version` if you want optimistic ETag checks on download). Treat `original.fileName` purely as untrusted display metadata.

[⬅️ Cookbook Index](README.md) · [Next: 🔁 Tus 1.0.0 Resumable Uploads ➡️](tus-resumable-uploads.md)
