# 0005: Server-generated keys, conditional create-only writes & best-effort rollback

- **Status:** Accepted
- **Date:** 2026-12-01

## Context

User-supplied filenames are untrusted input: they can contain path traversal sequences (`../`), invalid OS characters, colliding names (`invoice.pdf`), or misleading extensions. Furthermore, batch uploads and multi-storage writes can fail partway through — leaving orphaned objects if rollback deletes blindly without version checks.

## Decision

1. **Server-generated opaque keys**: `UploadPipeline` generates a unique opaque `ValidatedUpload.Key` per file. Original filenames remain metadata (`ValidatedUpload.Original.FileName`) and are never used as storage paths.
2. **Strict create-only (no-overwrite) semantics on every storage backend**:
   - Local disk, SFTP, FTPS, SMB2/3, WebDAV, Azure Files: write to a temporary `.partial` path and atomically rename/move with overwrite disabled (`overwrite: false`, `SSH_FXP_RENAME`, `ReplaceIfExists=false`, `MOVE` with `Overwrite: F`, `replace-if-exists: false`).
   - Cloud object stores: `If-None-Match: *` (Azure Blob, S3), `ifGenerationMatch=0` (GCS).
   - Cloud drives: `conflictBehavior: fail` (SharePoint, OneDrive), pre-generated unique file ID (Google Drive), `mode: add` + `strict_conflict: true` (Dropbox), `409 item_name_in_use` (Box).
   - Artifact registries: pre-upload `HEAD` existence check (Artifactory), feed `409 Conflict` (NuGet v3).
3. **Version-checked best-effort rollback**:
   - `StoreAsync` returns `StorageReceipt(Id, Version)` **only after confirmation**.
   - If a later file in a batch (or a peer target under a strict composite write policy) fails, compensating `DeleteAsync(receipt)` uses conditional version/ETag/generation/revision checks wherever the backend protocol supports them.
   - Rollback is explicitly documented as **best-effort**, not a distributed 2PC transaction; network timeouts after server commit require provider-side reconciliation (e.g., S3 lifecycle rules for abandoned multipart parts).

## Alternatives Considered

1. **Use sanitized user filenames as storage keys**: Still suffers from silent overwrite races, encoding edge cases across 16 backends, and information leakage in URLs/logs. Rejected.
2. **Claim distributed transactionality via an outbox database**: Adds mandatory database coupling to a storage-agnostic library. Rejected; apps needing guaranteed reconciliation can wrap receipts in their own outbox/reconciliation job.

## Consequences

- ✅ Zero path-traversal risk across all 16 storage backends.
- ✅ Eliminates accidental data loss from concurrent uploads colliding on the same name.
- ✅ Conditional rollback prevents deleting a newer version of an object.
- ⚠️ Backends without protocol-level conditional delete (SFTP, Azure Files, Google Drive, Artifactory, NuGet) require app-owned private directories/prefixes and provider-side reconciliation for ambiguous network failures.
