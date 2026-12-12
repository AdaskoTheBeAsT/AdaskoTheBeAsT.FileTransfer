# 0020: Durable Multi-Pod `IUploadJobStore` via Dapper (`AdaskoTheBeAsT.FileTransfer.JobStore.Dapper`)

- **Status:** Accepted
- **Date:** 2026-12-12

## Context

Modes 2A, 2B, and 3 (ADRs [0016](0016-deferred-preliminary-store-worker-mode-2a.md), [0017](0017-async-cloud-scan-verdict-pipeline-mode-2b.md), and [0018](0018-direct-to-cloud-hybrid-routing-and-domain-events.md)) depend on `IUploadJobStore` (`IUploadJobReader`, `IUploadJobWriter`, `IUploadJobQueryStore`) for durable state transitions, multi-engine verdict quorum accumulation, quarantine expiration reaping, and Mode 3 object-key lookup.

`AdaskoTheBeAsT.FileTransfer` ships `InMemoryUploadJobStore` out of the box for single-node hosts and tests, but multi-pod Kubernetes/container deployments require a durable shared store that:
1. Enforces atomic `TryTransitionAsync` (`WHERE job_id = @JobId AND status = @ExpectedStatus`) so competing workers or HTTP cancellation requests cannot double-claim or double-promote a job.
2. Enforces optimistic compare-and-swap (CAS) in `TryUpdateAsync` so concurrent Topology B/C verdict arrivals from independent scanning engines do not clobber each other's `EngineVerdicts`.
3. Indexes status, non-terminal expiry timestamps, and active quarantine object keys without scanning full job payloads.
4. Remains lightweight, AOT/DI-friendly, and database-vendor agnostic without dragging in a heavyweight ORM or locking callers to a single RDBMS.

## Decision

Introduce **`AdaskoTheBeAsT.FileTransfer.JobStore.Dapper`**, a dedicated NuGet package implementing `IUploadJobStore` over **Dapper** and standard `System.Data.Common.DbConnection`:

1. **Pluggable SQL Dialect Strategy (`IDapperUploadJobSqlDialect` — OCP):**
   - Ships built-in dialects for **SQLite** (`SqliteDapperUploadJobSqlDialect`), **SQL Server** (`SqlServerDapperUploadJobSqlDialect`), **PostgreSQL** (`PostgreSqlDapperUploadJobSqlDialect`), **MySQL / MariaDB** (`MySqlDapperUploadJobSqlDialect`), and **Oracle Database 12c+** (`OracleDapperUploadJobSqlDialect`).
   - Callers supply their preferred ADO.NET driver (`Microsoft.Data.Sqlite`, `Microsoft.Data.SqlClient`, `Npgsql`, `MySqlConnector` / `MySql.Data`, `Oracle.ManagedDataAccess.Core`, etc.) via `Func<DbConnection>` or `IDapperUploadJobConnectionFactory`; the package takes no hard dependency on any specific RDBMS driver.
2. **Validated Identifiers & Parameterized Queries (Fail-Closed Security):**
   - `DapperUploadJobStoreOptions` validates optional schema names and custom table names against `^[A-Za-z_][A-Za-z0-9_]{0,63}$` at configuration time before quoting identifiers into SQL.
   - All runtime values are passed exclusively as Dapper parameters.
3. **Hybrid Relational + JSON Schema with Row-Version CAS:**
   - Primary table (`upload_jobs`): `job_id`, `owner_id`, `mode`, `status`, `is_terminal`, `created_at_utc_ticks`, `updated_at_utc_ticks`, `expires_at_utc_ticks`, `row_version`, and `payload_json`.
   - Secondary lookup table (`upload_job_quarantine_keys`): `(job_id, object_key)` populated only for non-terminal jobs and cleared atomically inside the same transaction when a job transitions to a terminal state (`Completed`, `Rejected`, `Failed`, `Canceled`, `Expired`) or is deleted.
   - `TryTransitionAsync` updates with `WHERE job_id = @JobId AND status = @ExpectedStatus`, incrementing `row_version`.
   - `TryUpdateAsync` executes a bounded read-transform-CAS loop (`WHERE job_id = @JobId AND row_version = @ExpectedRowVersion`, default max 16 attempts) inside a transaction that also refreshes quarantine keys.
4. **Optional Idempotent Schema Initialization:**
   - `DapperUploadJobSchemaInitializer.EnsureSchemaAsync(...)` executes idempotent DDL statements (`CREATE TABLE IF NOT EXISTS` for SQLite/PostgreSQL/MySQL, `IF OBJECT_ID(...) IS NULL` for SQL Server, and `SQLCODE -955/-1408` PL/SQL guards for Oracle) for quick bootstrap and tests, while production teams may apply the same DDL through their preferred migration tool (FluentMigrator, DbUp, Flyway, Liquibase).
   - Oracle dialect specifics: uses `:Param` bind syntax (`:UploadMode` instead of reserved `:Mode`), omits trailing semicolons on DML, uses `upload_mode` column instead of Oracle's reserved `MODE` keyword, `owner_id VARCHAR2(256 CHAR) NULL` (since Oracle treats `""` as `NULL`), `NUMBER(18) DEFAULT 1 NOT NULL` for `row_version`, `CLOB` for `payload_json` (bound via `CreatePayloadJsonParameter` setting `BindByName = true` and `OracleDbType.Clob` without Dapper's negative `Size = -1`), and `FETCH FIRST :Limit ROWS ONLY`. MySQL dialect specifics: defines secondary indexes inline inside `CREATE TABLE IF NOT EXISTS` (compatible with MySQL 8/9 and MariaDB without `CREATE INDEX IF NOT EXISTS`) and uses `utf8mb4_bin` on `object_key` to preserve case-sensitive cloud object keys.
5. **DI Registration:**
   - `services.AddDapperUploadJobStore(connectionFactory, dialect, configure)` replaces `IUploadJobStore` and wires `IUploadJobReader`, `IUploadJobWriter`, and `IUploadJobQueryStore` to the same singleton instance.

## Alternatives Considered

- **EF Core (`JobStore.EntityFrameworkCore`):** Rejected as the initial relational store because it introduces heavy transitive dependencies, DbContext pooling/migration coupling across EF Core provider packages, and unnecessary change-tracking overhead for a narrow two-table CAS state machine. A future EF Core package remains possible alongside Dapper because both target `IUploadJobStore`.
- **Redis-only job store:** Useful for ephemeral TTL workflows, but lacks durable audit history and requires Lua scripting for multi-index queries (`ListByStatusAsync`, `ListExpiredAsync`, `FindByQuarantineObjectKeyAsync`).

## Consequences

- Multi-pod deployments gain durable, race-free Mode 2A/2B/3 job persistence with minimal dependencies (`Dapper` + caller's ADO.NET provider).
- Concurrent multi-engine verdict accumulation in Topology B/C is serialized safely via `row_version` CAS without external distributed locks.
- Schema changes to `UploadJob` nested records remain backward-compatible via `payload_json` without requiring column migrations on every new metadata field.
