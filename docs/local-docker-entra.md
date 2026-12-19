# Local Docker Testing with Microsoft Entra ID and Host Folder Stores

This guide walks through running the full `AdaskoTheBeAsT.FileTransfer` stack locally in Docker (`UploadApi`, `ClamAV`, `YARA-X`, and the Angular, React, and Vue frontends) with:

- **Microsoft Entra ID authentication** supporting both modes at runtime:
  - **BFF OIDC Cookie** (`HttpOnly`, `SameSite=Strict` cookie signed in by `UploadApi` using the API Client ID and API Client Secret via a Docker file secret).
  - **SPA MSAL PKCE + JWT Bearer** (`@azure/msal-browser` with **memory-only** token cache using the Frontend Client ID to acquire a delegated access token for the API).
- **Normal host folders** bind-mounted as the **staging**, **intermediate (quarantine)**, and **final** stores so you can inspect files directly on disk.
- **Zero secrets in Git or Docker images** (`.env`, `secrets/*`, and `local-stores/` are ignored in both `.gitignore` and `.dockerignore`).

---

## 1. Configure Your Microsoft Entra ID App Registrations

You have two existing app registrations in Microsoft Entra ID: one for the **API (backend)** and one for the **Frontend (SPA)**. Verify the settings below in **Azure Portal -> Microsoft Entra ID -> App registrations**.

### A. Backend / API App Registration (`ENTRA_API_CLIENT_ID`)

1. **Authentication -> Add a platform -> Web** (required for **BFF OIDC Cookie** mode):
   Add these Redirect URIs for whichever frontends you plan to test:
   - `http://localhost:4200/signin-oidc` (Angular)
   - `http://localhost:4210/signin-oidc` (React)
   - `http://localhost:4220/signin-oidc` (Vue)
   - `http://localhost:53921/signin-oidc` (optional, direct API access)

   Do **not** enable Implicit grant (Access tokens / ID tokens checkboxes stay unchecked; `UploadApi` uses Authorization Code + PKCE).
2. **Certificates & secrets -> Client secrets**:
   Ensure you have an active client secret **Value** (copy the *Value*, not the *Secret ID*). You will place it in `secrets/entra_api_client_secret.txt`.
3. **Expose an API** (required for **SPA MSAL PKCE + JWT Bearer** mode):
   - Set **Application ID URI** (default: `api://<ENTRA_API_CLIENT_ID>`).
   - Click **Add a scope**:
     - Scope name: `access_as_user` (or match your chosen `ENTRA_REQUIRED_SCOPE`)
     - Who can consent: `Admins and users`
     - State: `Enabled`
   - Optional: under **Authorized client applications**, click **Add a client application**, enter your `ENTRA_FRONTEND_CLIENT_ID`, and check `access_as_user` to pre-authorize the SPA without extra consent prompts.
4. **Token configuration / Manifest (recommended)**:
   - Confirm `api.requestedAccessTokenVersion` is `2` in the API app manifest so Entra ID issues v2 JWT access tokens with the `azp` claim and clean `api://<ENTRA_API_CLIENT_ID>` audience. (`UploadApi` also supports v1 `appid` and `https://sts.windows.net/{tenantId}/` issuers if your existing registration uses v1.)

### B. Frontend / SPA App Registration (`ENTRA_FRONTEND_CLIENT_ID`)

1. **Authentication -> Add a platform -> Single-page application (SPA)** (required for **SPA MSAL PKCE + JWT Bearer** mode):
   Add these Redirect URIs:
   - `http://localhost:4200` (Angular)
   - `http://localhost:4210` (React)
   - `http://localhost:4220` (Vue)

   Leave Implicit grant checkboxes unchecked (MSAL v5 uses Authorization Code + PKCE).
2. **API permissions**:
   - Click **Add a permission -> My APIs -> <Your API App Registration> -> Delegated permissions**.
   - Select `access_as_user` (matching `ENTRA_REQUIRED_SCOPE`) and click **Add permissions**.
   - If your tenant requires admin consent, click **Grant admin consent**.

---

## 2. Create Local Git-Ignored Config, Secret File, and Host Store Folders

From the repository root:

```powershell
# 1. Create your local .env from the template (git-ignored)
Copy-Item .env.example .env

# 2. Store ONLY the API Client Secret value in the git-ignored Docker secret file
Set-Content -Path .\secrets\entra_api_client_secret.txt -Value '<paste-your-api-client-secret-value>' -NoNewline

# 3. Create the host folders for staging, intermediate (quarantine), final store, and DataProtection keys
New-Item -ItemType Directory -Force -Path .\local-stores\staging, .\local-stores\intermediate, .\local-stores\final, .\local-stores\keys, .\local-stores\yarax-rules | Out-Null
```

Edit `.env` and replace the placeholder GUIDs with your real values:

- `ENTRA_TENANT_ID` — your Entra Directory (tenant) ID
- `ENTRA_API_CLIENT_ID` — your Backend/API Application (client) ID
- `ENTRA_FRONTEND_CLIENT_ID` — your Frontend/SPA Application (client) ID
- Optionally change `LOCAL_INTERMEDIATE_DIR` and `LOCAL_FINAL_DIR` to any normal folders on your host (for example `D:/Temp/FileTransfer/intermediate` and `D:/Temp/FileTransfer/final`).

> **Security check before you ever commit or push:**
> ```powershell
> git check-ignore -v .env secrets/entra_api_client_secret.txt local-stores/final
> git status
> ```
> All three paths must report as ignored by `.gitignore` and must never appear in `git status`.

---

## 3. Start the Docker Compose Stack

Build and start all services (`api`, `clamd`, `yarax`, `frontend-angular`, `frontend-react`, `frontend-vue`):

```powershell
docker compose -f compose.entra.yaml up --build
```

Note: on the very first run, seed both scanners once as described in [Section 4](#4-scanner-signature-caching-offline-mode-and-central-caches) (`clamd` downloads ClamAV signatures into `clamav-signatures` automatically on first boot, and `YARAX_FORGE_AUTO_UPDATE=true` compiles all YARA Forge `Full` rules into `./local-stores/yarax-rules`). Subsequent runs reuse both caches offline with zero external download requests.

To start only one frontend (for example Angular) alongside the backend services:

```powershell
docker compose -f compose.entra.yaml up --build api clamd yarax frontend-angular
```

---

## 4. Scanner Signature Caching, Offline Mode, and Central Caches

Both `clamd` (`clamav/clamav:1.4`) and `yarax` (`adaskothebeast/yarax-webapi:chiseled`) are configured to **cache signatures/rules persistently and keep automatic updates disabled by default** (`CLAMAV_NO_FRESHCLAMD=true` and `YARAX_FORGE_AUTO_UPDATE=false`) so frequent container restarts never hit ClamAV's CDN (`HTTP 429`) or GitHub's unauthenticated API rate limit (`60 req/hr`).

### A. Initial Run: Download All Signatures & YARA Forge Rules Once

1. **Create the local cache folder (if using the default repo-local cache):**
   ```powershell
   New-Item -ItemType Directory -Force -Path .\local-stores\yarax-rules | Out-Null
   ```
   *(On native Linux, also run `sudo chown -R 1654:1654 ./local-stores/yarax-rules` because `yarax-webapi:chiseled` runs as non-root UID `1654`. ClamAV's `/init` automatically sets ownership on `/var/lib/clamav`.)*

2. **Seed ClamAV + YARA Forge (`Full`) once:**
   - When the ClamAV cache has no `main.cvd` yet, `clamav/clamav:1.4`'s `/init` automatically runs one initial `freshclam` download (`main.cvd`, `daily.cvd`, `bytecode.cvd`) even with `CLAMAV_NO_FRESHCLAMD=true`, and skips starting the background `freshclam` daemon afterward.
   - Temporarily enable `YARAX_FORGE_AUTO_UPDATE=true` so `yarax` downloads and compiles the complete YARA Forge `Full` package (`yara-forge-full.yrxc` + `yara-forge-manifest.json`) into `/data/rules`:

   ```powershell
   # PowerShell
   $env:YARAX_FORGE_AUTO_UPDATE='true'
   docker compose -f compose.entra.yaml up -d clamd yarax
   # Wait until logs show: Synced YARA Forge rules (Full, tag ...): compiled ... rules to '/data/rules/yara-forge-full.yrxc'
   docker compose -f compose.entra.yaml logs -f yarax
   ```

   ```bash
   # Bash / Linux / macOS
   YARAX_FORGE_AUTO_UPDATE=true docker compose -f compose.entra.yaml up -d clamd yarax
   docker compose -f compose.entra.yaml logs -f yarax
   ```

### B. Disable Automatic Updates for Normal Offline Runs (Default)

Once `yara-forge-full.yrxc` is written and `clamd` reports healthy, clear the temporary `YARAX_FORGE_AUTO_UPDATE` override (defaults are `CLAMAV_NO_FRESHCLAMD=true` and `YARAX_FORGE_AUTO_UPDATE=false`) and bring up the full stack:

```powershell
# PowerShell
Remove-Item Env:YARAX_FORGE_AUTO_UPDATE -ErrorAction SilentlyContinue
docker compose -f compose.entra.yaml up -d --build
```

```bash
# Bash / Linux / macOS
unset YARAX_FORGE_AUTO_UPDATE
docker compose -f compose.entra.yaml up -d --build
```

- **ClamAV** loads `main.cvd`, `daily.cld`, and `bytecode.cvd` directly from cache with **zero** calls to `database.clamav.net`.
- **YARA-X** loads `yara-forge-full.yrxc` directly from `/data/rules` with **zero** calls to `api.github.com`.
- Always stop the stack with `docker compose -f compose.entra.yaml down` (do **not** pass `-v`, which deletes Docker named volumes like `clamav-signatures`).

### C. Refresh Manually or Re-Enable Automatic Updates Later

**Option 1 — Manual one-off refresh (keeps background daemons off):**
- Refresh ClamAV signatures on demand:
  ```powershell
  docker compose -f compose.entra.yaml exec clamd freshclam
  ```
- Refresh YARA Forge rules on demand (single startup check; skips archive download if the release tag in `yara-forge-manifest.json` is already current):
  ```powershell
  $env:YARAX_FORGE_AUTO_UPDATE='true'
  docker compose -f compose.entra.yaml up -d --force-recreate yarax
  docker compose -f compose.entra.yaml logs -f yarax   # wait for "Synced YARA Forge rules" or "already up to date", then Ctrl+C
  Remove-Item Env:YARAX_FORGE_AUTO_UPDATE -ErrorAction SilentlyContinue
  docker compose -f compose.entra.yaml up -d --force-recreate yarax
  ```

**Option 2 — Re-enable continuous automatic updates in `.env`:**
```dotenv
# ClamAV: start freshclam daemon (1 check/day avoids ClamAV CDN 429 rate limits)
CLAMAV_NO_FRESHCLAMD=false
FRESHCLAM_CHECKS=1

# YARA-X: check YARA Forge on startup and every 24h (Package: Core | Extended | Full)
YARAX_FORGE_AUTO_UPDATE=true
YARAX_FORGE_PACKAGE=Full
YARAX_FORGE_SYNC_ON_STARTUP=true
YARAX_FORGE_UPDATE_INTERVAL=24:00:00
```
Then recreate both scanner containers:
```powershell
docker compose -f compose.entra.yaml up -d --force-recreate clamd yarax
```
*(Tip: if multiple machines share a NAT IP and hit GitHub's 60 req/hr unauthenticated limit while `YARAX_FORGE_AUTO_UPDATE=true`, supply a read-only GitHub token via `YaraXConfiguration__YaraForge__GitHubToken` to raise the limit to 5,000 req/hr.)*

### D. Create Central Caches Shared Across Multiple Projects or Machines

#### Pattern 1 — Central Host Folders (Simplest on One Workstation)
1. Create shared cache folders outside any Git repository:
   ```powershell
   # Windows (PowerShell)
   New-Item -ItemType Directory -Force -Path D:\docker-cache\clamav, D:\docker-cache\yarax-rules | Out-Null
   ```
   ```bash
   # Linux / macOS
   sudo mkdir -p /var/cache/filetransfer/clamav /var/cache/filetransfer/yarax-rules
   sudo chown -R 1654:1654 /var/cache/filetransfer/yarax-rules
   ```
2. *(Optional)* Copy any signatures/rules you already downloaded so you do not download them again:
   ```powershell
   # Copy existing Docker named volume into D:\docker-cache\clamav
   docker run --rm -v adaskothebeastfiletransfer_clamav-signatures:/src:ro -v D:/docker-cache/clamav:/dst alpine sh -c "cp -a /src/. /dst/"

   # Copy existing YARA-X compiled rules into D:\docker-cache\yarax-rules
   Copy-Item .\local-stores\yarax-rules\* D:\docker-cache\yarax-rules\
   ```
3. Point `.env` in **every** repo/worktree on the machine to the central folders:
   ```dotenv
   CLAMAV_SIGNATURES_SOURCE=D:/docker-cache/clamav
   YARAX_RULES_SOURCE=D:/docker-cache/yarax-rules
   ```
   *(Linux/macOS: `/var/cache/filetransfer/clamav` and `/var/cache/filetransfer/yarax-rules`.)*

> **Concurrent stacks note:** If two Compose stacks run at the same time against the same central cache folders, keep automatic updates disabled (`CLAMAV_NO_FRESHCLAMD=true`, `YARAX_FORGE_AUTO_UPDATE=false`) and refresh from a single updater command so two containers never write to the same cache files concurrently.

#### Pattern 2 — External Shared Docker Named Volumes (Best on Linux / WSL2)
External Docker volumes deliver native container filesystem performance and are **never** deleted by `docker compose down -v`:
1. Create the shared volumes once (and grant UID `1654` ownership for YARA-X):
   ```powershell
   docker volume create shared-clamav-signatures
   docker volume create shared-yarax-rules
   docker run --rm -v shared-yarax-rules:/data/rules alpine chown -R 1654:1654 /data/rules
   ```
2. Add a small reusable override file (for example `compose.central-cache.yaml`):
   ```yaml
   services:
     clamd:
       volumes:
         - shared-clamav-signatures:/var/lib/clamav
     yarax:
       volumes:
         - shared-yarax-rules:/data/rules

   volumes:
     shared-clamav-signatures:
       external: true
     shared-yarax-rules:
       external: true
   ```
3. Launch any stack with the override:
   ```powershell
   docker compose -f compose.entra.yaml -f compose.central-cache.yaml up -d
   ```

#### Pattern 3 — Team / Multi-Machine / CI Central Mirror
- **ClamAV:** Run Cisco's official [`cvdupdate`](https://github.com/Cisco-Talos/cvdupdate) on an internal server or container and configure `clamd` with `FRESHCLAM_CONF_PrivateMirror=http://cvd-mirror.internal` and `FRESHCLAM_CONF_ScriptedUpdates=no` so all developer machines and CI runners pull from your internal mirror rather than `database.clamav.net`.
- **YARA-X:** Run one scheduled sync job to produce `yara-forge-full.yrxc` + `yara-forge-manifest.json`, publish those files to an internal artifact store or read-only shared mount (SMB/NFS/Azure Files), and mount that directory read-only (`:ro`) at `/data/rules` with `YARAX_FORGE_AUTO_UPDATE=false`.

---

## 5. Test Both Authentication Modes and Inspect Host Folders

Open any of the frontends in your browser (use `http://localhost:...`, not `127.0.0.1`, so URLs match your Entra ID Redirect URIs):

- **Angular:** `http://localhost:4200`
- **React:** `http://localhost:4210`
- **Vue:** `http://localhost:4220`

1. Click **Live Upload API** in the top-right mode switch.
2. Under **Authentication mode**, test both flows:
   - **BFF OIDC Cookie (`HttpOnly`, `SameSite=Strict`)**:
     - Click **Sign in with Microsoft Entra ID (BFF)**.
     - Complete Entra ID sign-in; you are redirected back to `/?mode=live&authMode=bff` with a server-issued `HttpOnly`, `SameSite=Strict` cookie (no tokens in browser JS or storage).
   - **SPA MSAL PKCE + JWT Bearer (in-memory token)**:
     - Switch the radio button to **SPA MSAL PKCE + JWT Bearer**.
     - Click **Sign in with Microsoft Entra ID (MSAL)**.
     - Complete sign-in in the Entra popup. The app acquires a delegated access token kept strictly in JS memory (`memoryStorage`), verifies it with `GET /auth/me`, and attaches `Authorization: Bearer <token>` to uploads, fetch-based SSE, and SignalR.
3. Choose a **Notification transport** (`SSE`, `SignalR`, or `None`) and an **Upload route**:
   - **Buffered form (`/uploads/form`)** or **Streaming multipart (`/uploads/stream`)**: uploads directly through validation + ClamAV + YARA-X and saves clean `.txt`, `.png`, or `.pdf` files into your **final store** (`./local-stores/final` or `LOCAL_FINAL_DIR`).
   - **Async Mode 2A (`/uploads/async`)** or **Hybrid threshold (`/uploads/hybrid` with files > 1 MiB)**: writes files first to your **intermediate (quarantine) store** (`./local-stores/intermediate` or `LOCAL_INTERMEDIATE_DIR`), scans asynchronously, promotes clean files into your **final store**, and removes quarantined files once finalized (or leaves rejected files out of the final store).

To stop the stack:

```powershell
docker compose -f compose.entra.yaml down
```

---

## 6. Security Safeguards Built Into This Setup

- **Secret isolation:** `ApiClientSecret` is mounted solely via Docker Compose file secrets at `/run/secrets/entra_api_client_secret`, never passed via `.env` or container environment variables, and never sent to any frontend container.
- **Git & Docker context isolation:** `.gitignore` and `.dockerignore` block `.env`, `.env.*` (except `.env.example`), `secrets/*` (except `secrets/README.md`), and `local-stores/`.
- **Strict token validation:** `UploadApi` pins issuer and `tid` to `ENTRA_TENANT_ID`, validates JWT audience, checks `azp`/`appid` against `ENTRA_FRONTEND_CLIENT_ID`, and enforces `ENTRA_REQUIRED_SCOPE`.
- **No browser storage tokens:** BFF uses `HttpOnly` + `SameSite=Strict` cookies (with `X-CSRF: 1` on `/auth/logout`), and SPA MSAL uses `BrowserCacheLocation.MemoryStorage` with `Authorization: Bearer` headers (no JWTs in `localStorage`, `sessionStorage`, or SSE query strings).
- **Hardened containers:** `api`, `yarax`, and all 3 frontend Nginx containers run non-root with `read_only: true`, `cap_drop: [ALL]`, `no-new-privileges:true`, and loopback-only (`127.0.0.1`) port bindings.
