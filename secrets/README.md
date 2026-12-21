# Local Docker Secrets (Git-Ignored)

Store your Microsoft Entra ID **API Client Secret** in a local file here so Docker Compose mounts it read-only at `/run/secrets/entra_api_client_secret` inside the `api` container (never passed as a plain environment variable and never baked into an image).

## Create the secret file

Create `secrets/entra_api_client_secret.txt` containing **only** the secret value from your Microsoft Entra ID API app registration (**Certificates & secrets** -> **Client secrets** -> **Value**, not the Secret ID).

PowerShell (Windows):

```powershell
Set-Content -Path .\secrets\entra_api_client_secret.txt -Value '<paste-your-api-client-secret-value>' -NoNewline
```

Bash (macOS / Linux):

```bash
printf '%s' '<paste-your-api-client-secret-value>' > ./secrets/entra_api_client_secret.txt
```

> **Linux host permission note:** The `api` container runs as non-root `$APP_UID` (`1654`). On Windows/macOS Docker Desktop bind mounts are readable automatically. On native Linux, ensure the file is readable by UID `1654` (for example `chmod 640` with matching group or `chown 1654` on a local copy outside shared directories).

## Verify Git ignores your secret

Every file in `secrets/` except this `README.md` is ignored by `.gitignore` and excluded from Docker build contexts by `.dockerignore`. Verify before committing:

```powershell
git check-ignore -v secrets/entra_api_client_secret.txt .env local-stores/final
git status
```

`secrets/entra_api_client_secret.txt`, `.env`, and `local-stores/` must never appear as untracked or staged files.
