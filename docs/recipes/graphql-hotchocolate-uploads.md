# 🔮 Recipe: GraphQL Uploads with HotChocolate 16

> **TL;DR:** Accept files via the GraphQL Multipart Request Specification (`Upload` scalar / `IFile`) in HotChocolate 16 and route every file through your named FileTransfer validation pipeline with clean `FILE_TRANSFER_*` error codes.

## 🎯 When to use this recipe

- ✅ Your API exposes a HotChocolate 16 GraphQL schema.
- ✅ You want GraphQL mutations to share the exact same MIME policies, malware scanners, and storage targets as your REST/gRPC/Tus endpoints.
- ✅ You want validation rejections mapped to structured GraphQL error extensions instead of leaking raw exception messages.

## 📦 Packages needed

```powershell
dotnet add package AdaskoTheBeAsT.FileTransfer.Source.HotChocolate --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.DependencyInjection --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Detector.Libmagic --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Scanner.FileScan --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileScan.Engine.ClamAV --version 1.0.0
```

## 🧩 Step 1: Register FileTransfer + HotChocolate Server

```csharp
using AdaskoTheBeAsT.FileTransfer;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileScan.Engine.ClamAV;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using AdaskoTheBeAsT.FileTransfer.Scanner.FileScan;
using AdaskoTheBeAsT.FileTransfer.Source.HotChocolate;

builder.Services.AddFileScanClamAvEngine(clam =>
{
    clam.Host = "127.0.0.1";
    clam.Port = 3310;
    clam.MaximumFileBytes = 25L * 1024 * 1024;
});

builder.Services.AddFileTransfer(ft => ft
    .AddStaging("shared", new UploadStagingOptions
    {
        Directory = Path.Combine(dataRoot, "staging"),
    })
    .AddHotChocolateUploads(o =>
    {
        o.PipelineName = "documents";
        o.TargetName = "disk";
        o.Limits = new UploadLimits { MaxFileBytes = 25L * 1024 * 1024 };
    })
    .AddPipeline("documents", p => p
        .UseStaging("shared")
        .AllowMimeTypes("application/pdf", "image/png", "image/jpeg")
        .RequireMimeExtensionMatch()
        .UseLibmagicMimeDetector()
        .UseFileScanEngine(new FileScanEngineUploadScannerOptions
        {
            MaximumFileBytes = 25L * 1024 * 1024,
        }))
    .AddDirectoryTarget("disk", Path.Combine(dataRoot, "final")));

builder.Services
    .AddGraphQLServer()
    .AddFileTransferUploads() // Registers the Upload scalar + HotChocolateUploadErrorFilter
    .AddQueryType<Query>()
    .AddMutationType<Mutation>();

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapGraphQL();
app.Run();
```

## 🧬 Step 2: Implement Single & Batch Upload Mutations

```csharp
using AdaskoTheBeAsT.FileTransfer;
using AdaskoTheBeAsT.FileTransfer.Source.HotChocolate;
using HotChocolate.Authorization;
using HotChocolate.Types;

public sealed class Mutation
{
    [Authorize(Policy = "write-uploads")]
    public async Task<UploadedFilePayload> UploadDocumentAsync(
        [GraphQLType(typeof(UploadType))] IFile file,
        string? tag,
        [Service] IHotChocolateUploadExecutor executor,
        CancellationToken ct)
    {
        var result = await executor.ExecuteAsync(
            file,
            new HotChocolateUploadExecutionOptions
            {
                FieldName = "document",
                Fields = tag is null ? null : [new UploadField("tag", tag)],
            },
            cancellationToken: ct);

        var stored = result.Files[0];
        return new UploadedFilePayload(
            stored.Storage.Id,
            stored.File.MimeType,
            stored.File.Extension,
            stored.File.Length);
    }

    [Authorize(Policy = "write-uploads")]
    public async Task<IReadOnlyList<UploadedFilePayload>> UploadBatchAsync(
        [GraphQLType(typeof(NonNullType<ListType<NonNullType<UploadType>>>))] IReadOnlyList<IFile> files,
        [Service] IHotChocolateUploadExecutor executor,
        CancellationToken ct)
    {
        // Override pipeline or target per mutation when needed!
        var result = await executor.ExecuteAsync(
            files,
            new HotChocolateUploadExecutionOptions
            {
                PipelineName = "documents",
                TargetName = "disk",
            },
            cancellationToken: ct);

        return result.Files
            .Select(f => new UploadedFilePayload(f.Storage.Id, f.File.MimeType, f.File.Extension, f.File.Length))
            .ToList();
    }
}

public sealed record UploadedFilePayload(string Id, string MimeType, string? Extension, long Length);
```

## 📤 Step 3: Send a Multipart GraphQL Request

```powershell
curl.exe --fail-with-body `
  -H "Authorization: Bearer $token" `
  -H "GraphQL-Preflight: 1" `
  -F 'operations={"query":"mutation($file: Upload!) { uploadDocument(file: $file) { id mimeType extension length } }","variables":{"file":null}}' `
  -F 'map={"0":["variables.file"]}' `
  -F "0=@invoice.pdf" `
  "https://localhost:5001/graphql"
```

## 🚨 Structured GraphQL Error Codes

`HotChocolateUploadErrorFilter` translates `UploadRejectedException` into sanitized GraphQL error codes under `errors[].extensions.code`:

| `UploadError` | GraphQL `extensions.code` |
| --- | --- |
| `InvalidUpload` | `FILE_TRANSFER_INVALID_UPLOAD` |
| `UnsupportedMediaType` | `FILE_TRANSFER_UNSUPPORTED_MEDIA_TYPE` |
| `TooLarge` | `FILE_TRANSFER_TOO_LARGE` |
| `MimeNotAllowed` | `FILE_TRANSFER_MIME_NOT_ALLOWED` |
| `Malware` | `FILE_TRANSFER_MALWARE` |
| `ScanIncomplete` | `FILE_TRANSFER_SCAN_INCOMPLETE` |
| `ScannerUnavailable` | `FILE_TRANSFER_SCANNER_UNAVAILABLE` |
| `Busy` | `FILE_TRANSFER_BUSY` |

> 💡 **CSRF tip:** Keep HotChocolate's `GraphQL-Preflight: 1` header enforcement enabled in production so browsers cannot trigger cross-site multipart mutations silently.

[⬅️ Cookbook Index](README.md) · [Next: 🔬 MIME Detection & Extension Validation ➡️](mime-detection-and-extension-validation.md)
