# 0012: Transport & protocol hardening (HTTPS, redirect-safe OAuth, pinned SSH/TLS, direct SMB2/3)

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

File transfer adapters talk to external cloud APIs, B2B servers, and corporate networks carrying sensitive bearer tokens, API keys, and credentials. Common real-world vulnerabilities in storage clients include:
- `HttpClient` silently following `302` redirects and leaking `Authorization` headers to untrusted hosts or CDN URLs.
- Trust-On-First-Use (TOFU) or disabled host-key/certificate validation on SFTP and FTPS enabling silent MITM attacks.
- Plaintext HTTP/FTP accidentally used in production.
- Mounting SMB shares at the Linux OS level (`mount.cifs`), which requires privileged containers (`CAP_SYS_ADMIN`) and leaks credentials across container boundaries.

## Decision

Enforce secure-by-default transport rules across every `Storage.*` package:

1. **HTTPS / TLS by default**: `Storage.WebDav`, `Storage.Artifactory`, `Storage.NuGet` reject `http://` URIs unless `AllowInsecureHttp = true` is explicitly set; `Storage.Ftp` defaults to `FtpEncryptionMode.Explicit` TLS and rejects `FtpEncryptionMode.None` unless `AllowInsecurePlaintext = true` is set.
2. **Redirect-stripped, cookie-free OAuth `HttpClient`s**: `Storage.OneDrive`, `Storage.SharePoint`, `Storage.GoogleDrive`, `Storage.Dropbox`, `Storage.Box`, `Storage.WebDav`, `Storage.Artifactory`, and `Storage.NuGet` configure dedicated named `HttpClient`s with `AllowAutoRedirect = false` and `UseCookies = false`. Pre-authenticated download redirects (e.g., Graph/Box `302` CDN links) are followed manually without forwarding the `Authorization` header.
3. **Mandatory SHA-256 host-key pinning for SFTP (`Storage.Sftp`)**: `hostKeySha256` is required; TOFU is disallowed.
4. **OS PKI + optional SHA-256 certificate pinning for FTPS (`Storage.Ftp`)**: Enforces `SslPolicyErrors.None` by default, or exact SHA-256 certificate fingerprint matching via `CertificateSha256`.
5. **Direct managed SMB2/SMB3 (`Storage.Smb`)**: Speaks SMB 2/3.1.1 directly over TCP 445 in managed code so Kubernetes/Docker containers never require privileged OS CIFS mounts.

## Alternatives Considered

1. **Default `HttpClient` with `AllowAutoRedirect = true`**: Risks leaking OAuth tokens to redirect targets and fails security audits. Rejected.
2. **Allow optional SFTP host-key check**: Developers frequently omit host-key verification under deadline pressure, turning SFTP into MITM-vulnerable transport. Rejected.

## Consequences

- ✅ Eliminates entire classes of MITM, credential-leak, and container-privilege escalation vulnerabilities out of the box.
- ✅ Explicit opt-in flags (`AllowInsecureHttp`, `AllowInsecurePlaintext`) keep local WireMock/dev tests ergonomic without compromising production defaults.
