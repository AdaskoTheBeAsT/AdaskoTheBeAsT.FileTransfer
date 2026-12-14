# 🔌 Recipe: Enterprise Protocols & Shares (SFTP, FTPS, SMB2/3, WebDAV, Azure Files)

> **TL;DR:** Deliver verified uploads to B2B SFTP/FTPS dropboxes, Windows/NAS SMB3 shares directly from Linux containers (without OS CIFS mounts!), Nextcloud/WebDAV servers, or Azure Files — all with atomic `.partial` + no-overwrite commits.

## 🎯 When to use this recipe

- ✅ You exchange files with B2B partners over **SFTP** or **FTPS**.
- ✅ You run Linux containers (Kubernetes/Docker) and need to write directly to corporate **SMB2/SMB3** shares without privileged `mount.cifs` volume mounts.
- ✅ You integrate with **Nextcloud / ownCloud / Synology / Apache `mod_dav`** over **WebDAV**, or **Azure Files** over REST.

## 📦 Pick Your Package(s)

Enterprise protocol and share providers ship in the standalone Layer 0 **`AdaskoTheBeAsT.Storage.*`** packages and bridge into `AddFileTransfer(...)` via `AddNamedStorageTarget`:

```powershell
dotnet add package AdaskoTheBeAsT.Storage.Sftp --version 1.0.0
dotnet add package AdaskoTheBeAsT.Storage.Ftp --version 1.0.0
dotnet add package AdaskoTheBeAsT.Storage.Smb --version 1.0.0
dotnet add package AdaskoTheBeAsT.Storage.WebDav --version 1.0.0
dotnet add package AdaskoTheBeAsT.Storage.AzureFiles --version 1.0.0
```

## 🔐 SFTP (Mandatory Pinned SHA-256 Host Key)

```csharp
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Storage.Sftp;
using Renci.SshNet;

var keyFile = new PrivateKeyFile("/run/secrets/sftp_ed25519");
var connection = new ConnectionInfo(
    host: "sftp.partner.example",
    port: 22,
    username: "uploader",
    new PrivateKeyAuthenticationMethod("uploader", keyFile));

builder.Services.AddStorageSftp(new SftpStorageOptions
{
    StoreName = "partner-sftp",
    Connection = connection,
    Directory = "/incoming",
    HostKeySha256 = "SHA256:AbCdEf...yourPinnedServerHostKey...",
});

builder.Services.AddFileTransfer(ft => ft
    .AddNamedStorageTarget("partner-sftp"));
```

- 🛡️ **Zero TOFU:** `HostKeySha256` is required — connections to unverified or spoofed SSH hosts fail immediately.
- 🔒 **Atomic commit:** Writes `.partial` with exclusive creation, then issues standard `SSH_FXP_RENAME` (non-overwriting).

## 🔒 FTPS (Explicit TLS by Default + Optional Cert Pinning)

```csharp
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Storage.Ftp;

builder.Services.AddStorageFtp(new FtpStorageOptions
{
    StoreName = "partner-ftps",
    Host = "ftps.partner.example",
    Port = 21,
    Username = ftpUser,
    Password = ftpPassword,
    Directory = "/incoming",
    // Optional SHA-256 certificate pin; omit to validate via standard OS PKI
    CertificateSha256 = "SHA256:...",
});

builder.Services.AddFileTransfer(ft => ft
    .AddNamedStorageTarget("partner-ftps"));
```

> ⚠️ Plaintext FTP (`FtpEncryptionMode.None`) is blocked unless `AllowInsecurePlaintext = true` is explicitly set.

## 🖥️ Direct SMB2 / SMB3 (Zero OS Mount Needed!)

```csharp
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Storage.Smb;

builder.Services.AddStorageSmb(new SmbStorageOptions
{
    StoreName = "corp-nas",
    Host = "fileserver.corp.local",
    ShareName = "uploads",
    Directory = "incoming",
    Domain = "CORP",
    Username = smbUser,
    Password = smbPassword,
    EnableSmb311 = true,
    EnsureDirectoryExists = true,
});

builder.Services.AddFileTransfer(ft => ft
    .AddNamedStorageTarget("corp-nas"));
```

- 🐳 **Container-friendly:** Pure managed SMB2/SMB3 over TCP 445 — no root capabilities or host CIFS mounts required.
- 🔒 **Atomic commit:** `FILE_CREATE` `.partial` file + rename with `ReplaceIfExists = false`.

## 🌐 WebDAV (RFC 4918 — Nextcloud, ownCloud, Synology/QNAP, Apache `mod_dav`)

```csharp
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Storage.WebDav;

builder.Services.AddStorageWebDav(new WebDavStorageOptions
{
    StoreName = "nextcloud",
    BaseUri = new Uri("https://cloud.example.com/remote.php/dav/files/uploader/"),
    Directory = "incoming",
    EnsureDirectoryExists = true,
    AuthenticateAsync = WebDavAuthentication.Basic(username, appPassword),
});

builder.Services.AddFileTransfer(ft => ft
    .AddNamedStorageTarget("nextcloud"));
```

- 🔒 **Atomic commit:** `PUT` `.partial` followed by `MOVE` with `Overwrite: F`. HTTPS is enforced unless `AllowInsecureHttp = true`.

## 🏢 Azure Files (REST API)

```csharp
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Storage.AzureFiles;
using Azure.Storage.Files.Shares;

var shareDirectory = new ShareClient(connectionString, "uploads")
    .GetDirectoryClient("incoming");

builder.Services.AddStorageAzureFiles(shareDirectory, o => o.StoreName = "azure-files");

builder.Services.AddFileTransfer(ft => ft
    .AddNamedStorageTarget("azure-files"));
```

- 🔒 **Atomic commit:** Range writes to a temporary file followed by rename with `replace-if-exists: false`.

[⬅️ Cookbook Index](README.md) · [Next: 📦 Artifact Registries (Artifactory & NuGet) ➡️](artifact-registries-artifactory-nuget.md)
