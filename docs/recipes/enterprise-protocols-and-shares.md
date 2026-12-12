# 🔌 Recipe: Enterprise Protocols & Shares (SFTP, FTPS, SMB2/3, WebDAV, Azure Files)

> **TL;DR:** Deliver verified uploads to B2B SFTP/FTPS dropboxes, Windows/NAS SMB3 shares directly from Linux containers (without OS CIFS mounts!), Nextcloud/WebDAV servers, or Azure Files — all with atomic `.partial` + no-overwrite commits.

## 🎯 When to use this recipe

- ✅ You exchange files with B2B partners over **SFTP** or **FTPS**.
- ✅ You run Linux containers (Kubernetes/Docker) and need to write directly to corporate **SMB2/SMB3** shares without privileged `mount.cifs` volume mounts.
- ✅ You integrate with **Nextcloud / ownCloud / Synology / Apache `mod_dav`** over **WebDAV**, or **Azure Files** over REST.

## 📦 Pick Your Package(s)

```powershell
dotnet add package AdaskoTheBeAsT.FileTransfer.Storage.Sftp --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Storage.Ftp --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Storage.Smb --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Storage.WebDav --version 1.0.0
dotnet add package AdaskoTheBeAsT.FileTransfer.Storage.AzureFiles --version 1.0.0
```

## 🔐 SFTP (Mandatory Pinned SHA-256 Host Key)

```csharp
using AdaskoTheBeAsT.FileTransfer.Storage.Sftp;
using Renci.SshNet;

var keyFile = new PrivateKeyFile("/run/secrets/sftp_ed25519");
var connection = new ConnectionInfo(
    host: "sftp.partner.example",
    port: 22,
    username: "uploader",
    new PrivateKeyAuthenticationMethod("uploader", keyFile));

builder.Services.AddFileTransfer(ft => ft
    .AddSftpTarget(
        "partner-sftp",
        connection,
        directory: "/incoming",
        hostKeySha256: "SHA256:AbCdEf...yourPinnedServerHostKey..."));
```

- 🛡️ **Zero TOFU:** `hostKeySha256` is required — connections to unverified or spoofed SSH hosts fail immediately.
- 🔒 **Atomic commit:** Writes `.partial` with exclusive creation, then issues standard `SSH_FXP_RENAME` (non-overwriting).

## 🔒 FTPS (Explicit TLS by Default + Optional Cert Pinning)

```csharp
using AdaskoTheBeAsT.FileTransfer.Storage.Ftp;

builder.Services.AddFileTransfer(ft => ft
    .AddFtpTarget("partner-ftps", new FtpUploadStorageOptions
    {
        Host = "ftps.partner.example",
        Port = 21,
        Username = ftpUser,
        Password = ftpPassword,
        Directory = "/incoming",
        // Optional SHA-256 certificate pin; omit to validate via standard OS PKI
        CertificateSha256 = "SHA256:...",
    }));
```

> ⚠️ Plaintext FTP (`FtpEncryptionMode.None`) is blocked unless `AllowInsecurePlaintext = true` is explicitly set.

## 🖥️ Direct SMB2 / SMB3 (Zero OS Mount Needed!)

```csharp
using AdaskoTheBeAsT.FileTransfer.Storage.Smb;

builder.Services.AddFileTransfer(ft => ft
    .AddSmbTarget("corp-nas", new SmbUploadStorageOptions
    {
        Host = "fileserver.corp.local",
        ShareName = "uploads",
        Directory = "incoming",
        Domain = "CORP",
        Username = smbUser,
        Password = smbPassword,
        EnableSmb311 = true,
        EnsureDirectoryExists = true,
    }));
```

- 🐳 **Container-friendly:** Pure managed SMB2/SMB3 over TCP 445 — no root capabilities or host CIFS mounts required.
- 🔒 **Atomic commit:** `FILE_CREATE` `.partial` file + rename with `ReplaceIfExists = false`.

## 🌐 WebDAV (RFC 4918 — Nextcloud, ownCloud, Synology/QNAP, Apache `mod_dav`)

```csharp
using AdaskoTheBeAsT.FileTransfer.Storage.WebDav;

builder.Services.AddFileTransfer(ft => ft
    .AddWebDavTarget("nextcloud", new WebDavUploadStorageOptions
    {
        BaseUri = new Uri("https://cloud.example.com/remote.php/dav/files/uploader/"),
        Directory = "incoming",
        EnsureDirectoryExists = true,
        AuthenticateAsync = WebDavAuthentication.Basic(username, appPassword),
    }));
```

- 🔒 **Atomic commit:** `PUT` `.partial` followed by `MOVE` with `Overwrite: F`. HTTPS is enforced unless `AllowInsecureHttp = true`.

## 🏢 Azure Files (REST API)

```csharp
using AdaskoTheBeAsT.FileTransfer.Storage.AzureFiles;
using Azure.Storage.Files.Shares;

var shareDirectory = new ShareClient(connectionString, "uploads")
    .GetDirectoryClient("incoming");

builder.Services.AddFileTransfer(ft => ft
    .AddAzureFilesTarget("azure-files", shareDirectory));
```

- 🔒 **Atomic commit:** Range writes to a temporary file followed by rename with `replace-if-exists: false`.

[⬅️ Cookbook Index](README.md) · [Next: 📦 Artifact Registries (Artifactory & NuGet) ➡️](artifact-registries-artifactory-nuget.md)
