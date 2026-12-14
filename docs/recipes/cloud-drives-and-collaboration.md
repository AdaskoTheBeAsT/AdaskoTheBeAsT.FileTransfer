# 📂 Recipe: Cloud Drives & Collaboration (SharePoint, OneDrive, Google Drive, Dropbox, Box)

> **TL;DR:** Upload verified files directly to Microsoft 365 (SharePoint / OneDrive), Google Drive, Dropbox, or Box — with exact staged byte lengths, redirect-safe OAuth clients that never leak bearer tokens, and streaming downloads.

## 🎯 When to use this recipe

- ✅ Your users collaborate on uploaded documents inside SharePoint libraries, OneDrive folders, Google Shared Drives, Dropbox, or Box.
- ✅ You want zero-trust scanning *before* a file ever enters a shared team workspace.
- ✅ You need exact per-file byte lengths for resumable upload sessions (supplied automatically by FileTransfer's private staging).

## 📦 Pick Your Package(s)

Cloud drive providers ship in the standalone Layer 0 **`AdaskoTheBeAsT.Storage.*`** packages and bridge into `AddFileTransfer(...)` via `AddNamedStorageTarget`:

```powershell
dotnet add package AdaskoTheBeAsT.Storage.SharePoint --version 1.0.0
dotnet add package AdaskoTheBeAsT.Storage.OneDrive --version 1.0.0
dotnet add package AdaskoTheBeAsT.Storage.GoogleDrive --version 1.0.0
dotnet add package AdaskoTheBeAsT.Storage.Dropbox --version 1.0.0
dotnet add package AdaskoTheBeAsT.Storage.Box --version 1.0.0
```

## 🗂️ SharePoint (Microsoft Graph)

Supply the Microsoft Graph **drive ID** (not the site ID) and ensure the target folder already exists:

```csharp
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Storage.SharePoint;

builder.Services.AddStorageSharePoint(
    sp => sp.GetRequiredService<ISharePointStorageClient>(),
    o =>
    {
        o.StoreName = "archive";
        o.Folder = "Incoming";
    });

builder.Services.AddFileTransfer(ft => ft
    .AddNamedStorageTarget("archive"));
```

- 🔒 **Create guard:** `conflictBehavior: fail` + exact staged byte length.
- 🔐 **Redirect safety:** Follows pre-authenticated `302` download URLs without forwarding your Graph `Authorization` header.

## ☁️ Microsoft OneDrive (Personal & Business)

```csharp
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Storage.OneDrive;
using Azure.Identity;

builder.Services.AddStorageOneDrive(
    _ => new DefaultAzureCredential(),
    o =>
    {
        o.StoreName = "onedrive";
        o.Target = OneDriveDriveTarget.User("alice@contoso.com"); // Or OneDriveDriveTarget.Me() / .Drive(driveId)
        o.Folder = "Incoming";
    });

builder.Services.AddFileTransfer(ft => ft
    .AddNamedStorageTarget("onedrive"));
```

## 📁 Google Drive (My Drive & Shared Drives)

```csharp
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Storage.GoogleDrive;

builder.Services.AddStorageGoogleDrive(
    ct => tokenService.GetGoogleDriveTokenAsync(ct),
    o =>
    {
        o.StoreName = "gdrive";
        o.FolderId = "1A2B3C_target_folder_id";
    });

builder.Services.AddFileTransfer(ft => ft
    .AddNamedStorageTarget("gdrive"));
```

- 🔒 **Create guard:** Pre-generates a unique Drive file ID and streams 8 MiB resumable chunks (`supportsAllDrives=true`).
- ↩️ **Rollback:** Moves the specific file ID to trash. Stage into a private folder before sharing with collaborators.

## 📦 Dropbox

```csharp
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Storage.Dropbox;

builder.Services.AddStorageDropbox(new DropboxStorageOptions
{
    StoreName = "dropbox",
    Folder = "/incoming",
    AccessTokenProvider = ct => tokenService.GetDropboxTokenAsync(ct),
});

builder.Services.AddFileTransfer(ft => ft
    .AddNamedStorageTarget("dropbox"));
```

- 🔒 **Create guard:** Upload session committed with `mode: add` and `strict_conflict: true` (no silent auto-rename).
- ↩️ **Rollback:** Deletes by file ID with revision precondition (`rev`).

## 📦 Box

```csharp
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Storage.Box;

builder.Services.AddStorageBox(new BoxStorageOptions
{
    StoreName = "box",
    FolderId = "123456789",
    AccessTokenProvider = ct => tokenService.GetBoxTokenAsync(ct),
});

builder.Services.AddFileTransfer(ft => ft
    .AddNamedStorageTarget("box"));
```

- ⚡ **Smart upload sizing:** Uses direct multipart for files under `20 MiB` and SHA-1 chunked upload sessions for files `>= 20 MiB`.
- 🌊 **Download handling:** Honors `202 Retry-After` readiness responses and follows `302` download redirects without leaking the Box bearer token.

## ⚠️ Redirect Safety When Constructing Stores Manually

The `AddStorage*` DI helpers automatically register a named `HttpClient` via `HttpStorageHelper.CreateSafeHttpHandler()` with `AllowAutoRedirect = false` and `UseCookies = false`. If you construct `OneDriveStorage`, `GoogleDriveStorage`, `DropboxStorage`, or `BoxStorage` manually, **always pass an `HttpClient` with automatic redirects disabled** so bearer tokens are never leaked to external redirect targets.

[⬅️ Cookbook Index](README.md) · [Next: 🔌 Enterprise Protocols & Shares ➡️](enterprise-protocols-and-shares.md)
