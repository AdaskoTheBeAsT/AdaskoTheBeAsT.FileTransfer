using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Reflection;
using Dapper;

namespace AdaskoTheBeAsT.FileTransfer.JobStore.Dapper;

/// <summary>
/// Pluggable SQL dialect supplying validated DDL and parameterized DML statements for <see cref="DapperUploadJobStore"/>.
/// </summary>
public interface IDapperUploadJobSqlDialect
{
    string DialectName { get; }

    IReadOnlyList<string> GetSchemaDdlStatements(DapperUploadJobStoreOptions options);

    string GetInsertJobSql(DapperUploadJobStoreOptions options);

    string GetSelectByIdSql(DapperUploadJobStoreOptions options);

    string GetTransitionJobSql(DapperUploadJobStoreOptions options);

    string GetCasUpdateJobSql(DapperUploadJobStoreOptions options);

    string GetDeleteJobSql(DapperUploadJobStoreOptions options);

    string GetInsertQuarantineKeySql(DapperUploadJobStoreOptions options);

    string GetDeleteQuarantineKeysSql(DapperUploadJobStoreOptions options);

    string GetListByStatusSql(DapperUploadJobStoreOptions options);

    string GetListExpiredSql(DapperUploadJobStoreOptions options);

    string GetFindByQuarantineKeySql(DapperUploadJobStoreOptions options);

    /// <summary>Detects primary-key or unique-constraint violations thrown by the underlying ADO.NET driver.</summary>
    bool IsDuplicateKeyException(DbException exception);

    /// <summary>
    /// Optionally creates a driver-specific Dapper parameter binding for <c>PayloadJson</c>. Dialects whose ADO.NET
    /// drivers reject Dapper's default <c>Size = -1</c> convention for strings longer than 4,000 characters (such as
    /// Oracle) override this to supply a <see cref="SqlMapper.ICustomQueryParameter"/> (for example binding as CLOB).
    /// Returning <see langword="null"/> uses Dapper's default string parameterizer.
    /// </summary>
    SqlMapper.ICustomQueryParameter? CreatePayloadJsonParameter(string payloadJson) => null;
}

/// <summary>SQLite SQL dialect for <see cref="DapperUploadJobStore"/>.</summary>
public sealed class SqliteDapperUploadJobSqlDialect : IDapperUploadJobSqlDialect
{
    public static SqliteDapperUploadJobSqlDialect Instance { get; } = new();

    public string DialectName => "sqlite";

    public IReadOnlyList<string> GetSchemaDdlStatements(DapperUploadJobStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        var jobs = Quote(options.JobsTableName);
        var keys = Quote(options.QuarantineKeysTableName);
        return
        [
            $"CREATE TABLE IF NOT EXISTS {jobs} (" +
            "job_id TEXT NOT NULL PRIMARY KEY, " +
            "owner_id TEXT NOT NULL, " +
            "mode INTEGER NOT NULL, " +
            "status INTEGER NOT NULL, " +
            "is_terminal INTEGER NOT NULL, " +
            "created_at_utc_ticks INTEGER NOT NULL, " +
            "updated_at_utc_ticks INTEGER NOT NULL, " +
            "expires_at_utc_ticks INTEGER NULL, " +
            "row_version INTEGER NOT NULL DEFAULT 1, " +
            "payload_json TEXT NOT NULL);",
            $"CREATE INDEX IF NOT EXISTS \"ix_{options.JobsTableName}_status\" ON {jobs} (status, created_at_utc_ticks);",
            $"CREATE INDEX IF NOT EXISTS \"ix_{options.JobsTableName}_expiry\" ON {jobs} (is_terminal, expires_at_utc_ticks);",
            $"CREATE TABLE IF NOT EXISTS {keys} (" +
            "job_id TEXT NOT NULL, " +
            "object_key TEXT NOT NULL, " +
            "PRIMARY KEY (job_id, object_key));",
            $"CREATE INDEX IF NOT EXISTS \"ix_{options.QuarantineKeysTableName}_key\" ON {keys} (object_key);",
        ];
    }

    public string GetInsertJobSql(DapperUploadJobStoreOptions options)
    {
        var jobs = Quote(options.JobsTableName);
        return $"INSERT INTO {jobs} " +
               "(job_id, owner_id, mode, status, is_terminal, created_at_utc_ticks, updated_at_utc_ticks, expires_at_utc_ticks, row_version, payload_json) " +
               "VALUES (@JobId, @OwnerId, @UploadMode, @Status, @IsTerminal, @CreatedAtUtcTicks, @UpdatedAtUtcTicks, @ExpiresAtUtcTicks, 1, @PayloadJson);";
    }

    public string GetSelectByIdSql(DapperUploadJobStoreOptions options) =>
        $"SELECT row_version AS RowVersion, payload_json AS PayloadJson FROM {Quote(options.JobsTableName)} WHERE job_id = @JobId;";

    public string GetTransitionJobSql(DapperUploadJobStoreOptions options) =>
        $"UPDATE {Quote(options.JobsTableName)} " +
        "SET status = @Status, is_terminal = @IsTerminal, updated_at_utc_ticks = @UpdatedAtUtcTicks, " +
        "expires_at_utc_ticks = @ExpiresAtUtcTicks, payload_json = @PayloadJson, row_version = row_version + 1 " +
        "WHERE job_id = @JobId AND status = @ExpectedStatus;";

    public string GetCasUpdateJobSql(DapperUploadJobStoreOptions options) =>
        $"UPDATE {Quote(options.JobsTableName)} " +
        "SET status = @Status, is_terminal = @IsTerminal, updated_at_utc_ticks = @UpdatedAtUtcTicks, " +
        "expires_at_utc_ticks = @ExpiresAtUtcTicks, payload_json = @PayloadJson, row_version = row_version + 1 " +
        "WHERE job_id = @JobId AND row_version = @ExpectedRowVersion;";

    public string GetDeleteJobSql(DapperUploadJobStoreOptions options) =>
        $"DELETE FROM {Quote(options.JobsTableName)} WHERE job_id = @JobId;";

    public string GetInsertQuarantineKeySql(DapperUploadJobStoreOptions options) =>
        $"INSERT INTO {Quote(options.QuarantineKeysTableName)} (job_id, object_key) VALUES (@JobId, @ObjectKey);";

    public string GetDeleteQuarantineKeysSql(DapperUploadJobStoreOptions options) =>
        $"DELETE FROM {Quote(options.QuarantineKeysTableName)} WHERE job_id = @JobId;";

    public string GetListByStatusSql(DapperUploadJobStoreOptions options) =>
        $"SELECT payload_json FROM {Quote(options.JobsTableName)} " +
        "WHERE status = @Status ORDER BY created_at_utc_ticks ASC LIMIT @Limit;";

    public string GetListExpiredSql(DapperUploadJobStoreOptions options) =>
        $"SELECT payload_json FROM {Quote(options.JobsTableName)} " +
        "WHERE is_terminal = 0 AND expires_at_utc_ticks IS NOT NULL AND expires_at_utc_ticks <= @CutoffTicks " +
        "ORDER BY expires_at_utc_ticks ASC LIMIT @Limit;";

    public string GetFindByQuarantineKeySql(DapperUploadJobStoreOptions options) =>
        $"SELECT j.payload_json FROM {Quote(options.JobsTableName)} j " +
        $"INNER JOIN {Quote(options.QuarantineKeysTableName)} k ON k.job_id = j.job_id " +
        "WHERE k.object_key = @ObjectKey AND j.is_terminal = 0 " +
        "ORDER BY j.created_at_utc_ticks DESC LIMIT 1;";

    public bool IsDuplicateKeyException(DbException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.ErrorCode == 19
               || exception.Message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase)
               || exception.Message.Contains("PRIMARY KEY constraint failed", StringComparison.OrdinalIgnoreCase);
    }

    private static string Quote(string identifier) => $"\"{identifier}\"";
}

/// <summary>Microsoft SQL Server SQL dialect for <see cref="DapperUploadJobStore"/>.</summary>
public sealed class SqlServerDapperUploadJobSqlDialect : IDapperUploadJobSqlDialect
{
    public static SqlServerDapperUploadJobSqlDialect Instance { get; } = new();

    public string DialectName => "sqlserver";

    public IReadOnlyList<string> GetSchemaDdlStatements(DapperUploadJobStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        var schema = string.IsNullOrWhiteSpace(options.SchemaName) ? "dbo" : options.SchemaName.Trim();
        var jobsObj = $"[{schema}].[{options.JobsTableName}]";
        var keysObj = $"[{schema}].[{options.QuarantineKeysTableName}]";
        return
        [
            $"IF OBJECT_ID(N'{jobsObj}', N'U') IS NULL BEGIN " +
            $"CREATE TABLE {jobsObj} (" +
            "job_id CHAR(36) NOT NULL PRIMARY KEY, " +
            "owner_id NVARCHAR(256) NOT NULL, " +
            "mode INT NOT NULL, " +
            "status INT NOT NULL, " +
            "is_terminal BIT NOT NULL, " +
            "created_at_utc_ticks BIGINT NOT NULL, " +
            "updated_at_utc_ticks BIGINT NOT NULL, " +
            "expires_at_utc_ticks BIGINT NULL, " +
            "row_version BIGINT NOT NULL DEFAULT 1, " +
            "payload_json NVARCHAR(MAX) NOT NULL); " +
            $"CREATE INDEX [ix_{options.JobsTableName}_status] ON {jobsObj} (status, created_at_utc_ticks); " +
            $"CREATE INDEX [ix_{options.JobsTableName}_expiry] ON {jobsObj} (is_terminal, expires_at_utc_ticks); " +
            "END;",
            $"IF OBJECT_ID(N'{keysObj}', N'U') IS NULL BEGIN " +
            $"CREATE TABLE {keysObj} (" +
            "job_id CHAR(36) NOT NULL, " +
            "object_key NVARCHAR(512) NOT NULL, " +
            $"CONSTRAINT [pk_{options.QuarantineKeysTableName}] PRIMARY KEY (job_id, object_key)); " +
            $"CREATE INDEX [ix_{options.QuarantineKeysTableName}_key] ON {keysObj} (object_key); " +
            "END;",
        ];
    }

    public string GetInsertJobSql(DapperUploadJobStoreOptions options) =>
        $"INSERT INTO {Qualify(options, options.JobsTableName)} " +
        "(job_id, owner_id, mode, status, is_terminal, created_at_utc_ticks, updated_at_utc_ticks, expires_at_utc_ticks, row_version, payload_json) " +
        "VALUES (@JobId, @OwnerId, @UploadMode, @Status, @IsTerminal, @CreatedAtUtcTicks, @UpdatedAtUtcTicks, @ExpiresAtUtcTicks, 1, @PayloadJson);";

    public string GetSelectByIdSql(DapperUploadJobStoreOptions options) =>
        $"SELECT row_version AS RowVersion, payload_json AS PayloadJson FROM {Qualify(options, options.JobsTableName)} WHERE job_id = @JobId;";

    public string GetTransitionJobSql(DapperUploadJobStoreOptions options) =>
        $"UPDATE {Qualify(options, options.JobsTableName)} " +
        "SET status = @Status, is_terminal = @IsTerminal, updated_at_utc_ticks = @UpdatedAtUtcTicks, " +
        "expires_at_utc_ticks = @ExpiresAtUtcTicks, payload_json = @PayloadJson, row_version = row_version + 1 " +
        "WHERE job_id = @JobId AND status = @ExpectedStatus;";

    public string GetCasUpdateJobSql(DapperUploadJobStoreOptions options) =>
        $"UPDATE {Qualify(options, options.JobsTableName)} " +
        "SET status = @Status, is_terminal = @IsTerminal, updated_at_utc_ticks = @UpdatedAtUtcTicks, " +
        "expires_at_utc_ticks = @ExpiresAtUtcTicks, payload_json = @PayloadJson, row_version = row_version + 1 " +
        "WHERE job_id = @JobId AND row_version = @ExpectedRowVersion;";

    public string GetDeleteJobSql(DapperUploadJobStoreOptions options) =>
        $"DELETE FROM {Qualify(options, options.JobsTableName)} WHERE job_id = @JobId;";

    public string GetInsertQuarantineKeySql(DapperUploadJobStoreOptions options) =>
        $"INSERT INTO {Qualify(options, options.QuarantineKeysTableName)} (job_id, object_key) VALUES (@JobId, @ObjectKey);";

    public string GetDeleteQuarantineKeysSql(DapperUploadJobStoreOptions options) =>
        $"DELETE FROM {Qualify(options, options.QuarantineKeysTableName)} WHERE job_id = @JobId;";

    public string GetListByStatusSql(DapperUploadJobStoreOptions options) =>
        $"SELECT TOP (@Limit) payload_json FROM {Qualify(options, options.JobsTableName)} " +
        "WHERE status = @Status ORDER BY created_at_utc_ticks ASC;";

    public string GetListExpiredSql(DapperUploadJobStoreOptions options) =>
        $"SELECT TOP (@Limit) payload_json FROM {Qualify(options, options.JobsTableName)} " +
        "WHERE is_terminal = 0 AND expires_at_utc_ticks IS NOT NULL AND expires_at_utc_ticks <= @CutoffTicks " +
        "ORDER BY expires_at_utc_ticks ASC;";

    public string GetFindByQuarantineKeySql(DapperUploadJobStoreOptions options) =>
        $"SELECT TOP (1) j.payload_json FROM {Qualify(options, options.JobsTableName)} j " +
        $"INNER JOIN {Qualify(options, options.QuarantineKeysTableName)} k ON k.job_id = j.job_id " +
        "WHERE k.object_key = @ObjectKey AND j.is_terminal = 0 " +
        "ORDER BY j.created_at_utc_ticks DESC;";

    public bool IsDuplicateKeyException(DbException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.Message.Contains("PRIMARY KEY constraint", StringComparison.OrdinalIgnoreCase)
               || exception.Message.Contains("UNIQUE KEY constraint", StringComparison.OrdinalIgnoreCase)
               || exception.Message.Contains("Cannot insert duplicate key", StringComparison.OrdinalIgnoreCase);
    }

    private static string Qualify(
        DapperUploadJobStoreOptions options,
        string table)
    {
        var schema = string.IsNullOrWhiteSpace(options.SchemaName) ? "dbo" : options.SchemaName.Trim();
        return $"[{schema}].[{table}]";
    }
}

/// <summary>PostgreSQL SQL dialect for <see cref="DapperUploadJobStore"/>.</summary>
public sealed class PostgreSqlDapperUploadJobSqlDialect : IDapperUploadJobSqlDialect
{
    public static PostgreSqlDapperUploadJobSqlDialect Instance { get; } = new();

    public string DialectName => "postgresql";

    public IReadOnlyList<string> GetSchemaDdlStatements(DapperUploadJobStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        var jobs = Qualify(options, options.JobsTableName);
        var keys = Qualify(options, options.QuarantineKeysTableName);
        return
        [
            $"CREATE TABLE IF NOT EXISTS {jobs} (" +
            "job_id CHAR(36) NOT NULL PRIMARY KEY, " +
            "owner_id TEXT NOT NULL, " +
            "mode INTEGER NOT NULL, " +
            "status INTEGER NOT NULL, " +
            "is_terminal SMALLINT NOT NULL, " +
            "created_at_utc_ticks BIGINT NOT NULL, " +
            "updated_at_utc_ticks BIGINT NOT NULL, " +
            "expires_at_utc_ticks BIGINT NULL, " +
            "row_version BIGINT NOT NULL DEFAULT 1, " +
            "payload_json TEXT NOT NULL);",
            $"CREATE INDEX IF NOT EXISTS \"ix_{options.JobsTableName}_status\" ON {jobs} (status, created_at_utc_ticks);",
            $"CREATE INDEX IF NOT EXISTS \"ix_{options.JobsTableName}_expiry\" ON {jobs} (is_terminal, expires_at_utc_ticks);",
            $"CREATE TABLE IF NOT EXISTS {keys} (" +
            "job_id CHAR(36) NOT NULL, " +
            "object_key TEXT NOT NULL, " +
            "PRIMARY KEY (job_id, object_key));",
            $"CREATE INDEX IF NOT EXISTS \"ix_{options.QuarantineKeysTableName}_key\" ON {keys} (object_key);",
        ];
    }

    public string GetInsertJobSql(DapperUploadJobStoreOptions options) =>
        $"INSERT INTO {Qualify(options, options.JobsTableName)} " +
        "(job_id, owner_id, mode, status, is_terminal, created_at_utc_ticks, updated_at_utc_ticks, expires_at_utc_ticks, row_version, payload_json) " +
        "VALUES (@JobId, @OwnerId, @UploadMode, @Status, @IsTerminal, @CreatedAtUtcTicks, @UpdatedAtUtcTicks, @ExpiresAtUtcTicks, 1, @PayloadJson);";

    public string GetSelectByIdSql(DapperUploadJobStoreOptions options) =>
        $"SELECT row_version AS RowVersion, payload_json AS PayloadJson FROM {Qualify(options, options.JobsTableName)} WHERE job_id = @JobId;";

    public string GetTransitionJobSql(DapperUploadJobStoreOptions options) =>
        $"UPDATE {Qualify(options, options.JobsTableName)} " +
        "SET status = @Status, is_terminal = @IsTerminal, updated_at_utc_ticks = @UpdatedAtUtcTicks, " +
        "expires_at_utc_ticks = @ExpiresAtUtcTicks, payload_json = @PayloadJson, row_version = row_version + 1 " +
        "WHERE job_id = @JobId AND status = @ExpectedStatus;";

    public string GetCasUpdateJobSql(DapperUploadJobStoreOptions options) =>
        $"UPDATE {Qualify(options, options.JobsTableName)} " +
        "SET status = @Status, is_terminal = @IsTerminal, updated_at_utc_ticks = @UpdatedAtUtcTicks, " +
        "expires_at_utc_ticks = @ExpiresAtUtcTicks, payload_json = @PayloadJson, row_version = row_version + 1 " +
        "WHERE job_id = @JobId AND row_version = @ExpectedRowVersion;";

    public string GetDeleteJobSql(DapperUploadJobStoreOptions options) =>
        $"DELETE FROM {Qualify(options, options.JobsTableName)} WHERE job_id = @JobId;";

    public string GetInsertQuarantineKeySql(DapperUploadJobStoreOptions options) =>
        $"INSERT INTO {Qualify(options, options.QuarantineKeysTableName)} (job_id, object_key) VALUES (@JobId, @ObjectKey);";

    public string GetDeleteQuarantineKeysSql(DapperUploadJobStoreOptions options) =>
        $"DELETE FROM {Qualify(options, options.QuarantineKeysTableName)} WHERE job_id = @JobId;";

    public string GetListByStatusSql(DapperUploadJobStoreOptions options) =>
        $"SELECT payload_json FROM {Qualify(options, options.JobsTableName)} " +
        "WHERE status = @Status ORDER BY created_at_utc_ticks ASC LIMIT @Limit;";

    public string GetListExpiredSql(DapperUploadJobStoreOptions options) =>
        $"SELECT payload_json FROM {Qualify(options, options.JobsTableName)} " +
        "WHERE is_terminal = 0 AND expires_at_utc_ticks IS NOT NULL AND expires_at_utc_ticks <= @CutoffTicks " +
        "ORDER BY expires_at_utc_ticks ASC LIMIT @Limit;";

    public string GetFindByQuarantineKeySql(DapperUploadJobStoreOptions options) =>
        $"SELECT j.payload_json FROM {Qualify(options, options.JobsTableName)} j " +
        $"INNER JOIN {Qualify(options, options.QuarantineKeysTableName)} k ON k.job_id = j.job_id " +
        "WHERE k.object_key = @ObjectKey AND j.is_terminal = 0 " +
        "ORDER BY j.created_at_utc_ticks DESC LIMIT 1;";

    public bool IsDuplicateKeyException(DbException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return string.Equals(exception.SqlState, "23505", StringComparison.Ordinal)
               || exception.Message.Contains(
                   "duplicate key value violates unique constraint",
                   StringComparison.OrdinalIgnoreCase);
    }

    private static string Qualify(
        DapperUploadJobStoreOptions options,
        string table) =>
        string.IsNullOrWhiteSpace(options.SchemaName)
            ? $"\"{table}\""
            : $"\"{options.SchemaName.Trim()}\".\"{table}\"";
}

/// <summary>MySQL / MariaDB SQL dialect for <see cref="DapperUploadJobStore"/> (compatible with MySqlConnector and MySql.Data).</summary>
public sealed class MySqlDapperUploadJobSqlDialect : IDapperUploadJobSqlDialect
{
    public static MySqlDapperUploadJobSqlDialect Instance { get; } = new();

    public string DialectName => "mysql";

    public IReadOnlyList<string> GetSchemaDdlStatements(DapperUploadJobStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        var jobs = Qualify(options, options.JobsTableName);
        var keys = Qualify(options, options.QuarantineKeysTableName);
        var statusIndex = BuildIndexName("ix_", options.JobsTableName, "_status");
        var expiryIndex = BuildIndexName("ix_", options.JobsTableName, "_expiry");
        var keyIndex = BuildIndexName("ix_", options.QuarantineKeysTableName, "_key");
        return
        [
            $"CREATE TABLE IF NOT EXISTS {jobs} (" +
            "job_id CHAR(36) NOT NULL PRIMARY KEY, " +
            "owner_id VARCHAR(256) NOT NULL, " +
            "mode INT NOT NULL, " +
            "status INT NOT NULL, " +
            "is_terminal TINYINT(1) NOT NULL, " +
            "created_at_utc_ticks BIGINT NOT NULL, " +
            "updated_at_utc_ticks BIGINT NOT NULL, " +
            "expires_at_utc_ticks BIGINT NULL, " +
            "row_version BIGINT NOT NULL DEFAULT 1, " +
            "payload_json LONGTEXT NOT NULL, " +
            $"INDEX `{statusIndex}` (status, created_at_utc_ticks), " +
            $"INDEX `{expiryIndex}` (is_terminal, expires_at_utc_ticks)" +
            ") ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;",
            $"CREATE TABLE IF NOT EXISTS {keys} (" +
            "job_id CHAR(36) NOT NULL, " +
            "object_key VARCHAR(512) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL, " +
            "PRIMARY KEY (job_id, object_key), " +
            $"INDEX `{keyIndex}` (object_key)" +
            ") ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;",
        ];
    }

    public string GetInsertJobSql(DapperUploadJobStoreOptions options) =>
        $"INSERT INTO {Qualify(options, options.JobsTableName)} " +
        "(job_id, owner_id, mode, status, is_terminal, created_at_utc_ticks, updated_at_utc_ticks, expires_at_utc_ticks, row_version, payload_json) " +
        "VALUES (@JobId, @OwnerId, @UploadMode, @Status, @IsTerminal, @CreatedAtUtcTicks, @UpdatedAtUtcTicks, @ExpiresAtUtcTicks, 1, @PayloadJson);";

    public string GetSelectByIdSql(DapperUploadJobStoreOptions options) =>
        $"SELECT row_version AS RowVersion, payload_json AS PayloadJson FROM {Qualify(options, options.JobsTableName)} WHERE job_id = @JobId;";

    public string GetTransitionJobSql(DapperUploadJobStoreOptions options) =>
        $"UPDATE {Qualify(options, options.JobsTableName)} " +
        "SET status = @Status, is_terminal = @IsTerminal, updated_at_utc_ticks = @UpdatedAtUtcTicks, " +
        "expires_at_utc_ticks = @ExpiresAtUtcTicks, payload_json = @PayloadJson, row_version = row_version + 1 " +
        "WHERE job_id = @JobId AND status = @ExpectedStatus;";

    public string GetCasUpdateJobSql(DapperUploadJobStoreOptions options) =>
        $"UPDATE {Qualify(options, options.JobsTableName)} " +
        "SET status = @Status, is_terminal = @IsTerminal, updated_at_utc_ticks = @UpdatedAtUtcTicks, " +
        "expires_at_utc_ticks = @ExpiresAtUtcTicks, payload_json = @PayloadJson, row_version = row_version + 1 " +
        "WHERE job_id = @JobId AND row_version = @ExpectedRowVersion;";

    public string GetDeleteJobSql(DapperUploadJobStoreOptions options) =>
        $"DELETE FROM {Qualify(options, options.JobsTableName)} WHERE job_id = @JobId;";

    public string GetInsertQuarantineKeySql(DapperUploadJobStoreOptions options) =>
        $"INSERT INTO {Qualify(options, options.QuarantineKeysTableName)} (job_id, object_key) VALUES (@JobId, @ObjectKey);";

    public string GetDeleteQuarantineKeysSql(DapperUploadJobStoreOptions options) =>
        $"DELETE FROM {Qualify(options, options.QuarantineKeysTableName)} WHERE job_id = @JobId;";

    public string GetListByStatusSql(DapperUploadJobStoreOptions options) =>
        $"SELECT payload_json FROM {Qualify(options, options.JobsTableName)} " +
        "WHERE status = @Status ORDER BY created_at_utc_ticks ASC LIMIT @Limit;";

    public string GetListExpiredSql(DapperUploadJobStoreOptions options) =>
        $"SELECT payload_json FROM {Qualify(options, options.JobsTableName)} " +
        "WHERE is_terminal = 0 AND expires_at_utc_ticks IS NOT NULL AND expires_at_utc_ticks <= @CutoffTicks " +
        "ORDER BY expires_at_utc_ticks ASC LIMIT @Limit;";

    public string GetFindByQuarantineKeySql(DapperUploadJobStoreOptions options) =>
        $"SELECT j.payload_json FROM {Qualify(options, options.JobsTableName)} j " +
        $"INNER JOIN {Qualify(options, options.QuarantineKeysTableName)} k ON k.job_id = j.job_id " +
        "WHERE k.object_key = @ObjectKey AND j.is_terminal = 0 " +
        "ORDER BY j.created_at_utc_ticks DESC LIMIT 1;";

    public bool IsDuplicateKeyException(DbException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.ErrorCode == 1062
               || exception.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase)
               || (string.Equals(exception.SqlState, "23000", StringComparison.Ordinal)
                   && exception.Message.Contains("PRIMARY", StringComparison.OrdinalIgnoreCase));
    }

    private static string Qualify(
        DapperUploadJobStoreOptions options,
        string table) =>
        string.IsNullOrWhiteSpace(options.SchemaName)
            ? $"`{table}`"
            : $"`{options.SchemaName.Trim()}`.`{table}`";

    private static string BuildIndexName(
        string prefix,
        string table,
        string suffix)
    {
        var maxTableLength = 64 - prefix.Length - suffix.Length;
        var safeTable = table.Length <= maxTableLength ? table : table[..maxTableLength];
        return $"{prefix}{safeTable}{suffix}";
    }
}

/// <summary>
/// Oracle Database (12c / 19c / 21c / 23ai) SQL dialect for <see cref="DapperUploadJobStore"/>
/// (compatible with Oracle.ManagedDataAccess.Core). Uses <c>:Param</c> bind syntax, omits trailing semicolons on DML,
/// and maps <see cref="UploadJob.Mode"/> to the <c>upload_mode</c> column to avoid Oracle's reserved <c>MODE</c> keyword.
/// </summary>
public sealed class OracleDapperUploadJobSqlDialect : IDapperUploadJobSqlDialect
{
    public static OracleDapperUploadJobSqlDialect Instance { get; } = new();

    public string DialectName => "oracle";

    public IReadOnlyList<string> GetSchemaDdlStatements(DapperUploadJobStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        var jobs = Qualify(options, options.JobsTableName);
        var keys = Qualify(options, options.QuarantineKeysTableName);
        var statusIndex = Qualify(options, $"ix_{options.JobsTableName}_status");
        var expiryIndex = Qualify(options, $"ix_{options.JobsTableName}_expiry");
        var keyIndex = Qualify(options, $"ix_{options.QuarantineKeysTableName}_key");
        var keysPk = $"\"pk_{options.QuarantineKeysTableName}\"";
        return
        [
            WrapIdempotentDdl(
                $"CREATE TABLE {jobs} (" +
                "job_id VARCHAR2(36) NOT NULL PRIMARY KEY, " +
                "owner_id VARCHAR2(256 CHAR) NULL, " +
                "upload_mode NUMBER(10) NOT NULL, " +
                "status NUMBER(10) NOT NULL, " +
                "is_terminal NUMBER(1) NOT NULL, " +
                "created_at_utc_ticks NUMBER(19) NOT NULL, " +
                "updated_at_utc_ticks NUMBER(19) NOT NULL, " +
                "expires_at_utc_ticks NUMBER(19) NULL, " +
                "row_version NUMBER(18) DEFAULT 1 NOT NULL, " +
                "payload_json CLOB NOT NULL)"),
            WrapIdempotentIndexDdl($"CREATE INDEX {statusIndex} ON {jobs} (status, created_at_utc_ticks)"),
            WrapIdempotentIndexDdl($"CREATE INDEX {expiryIndex} ON {jobs} (is_terminal, expires_at_utc_ticks)"),
            WrapIdempotentDdl(
                $"CREATE TABLE {keys} (" +
                "job_id VARCHAR2(36) NOT NULL, " +
                "object_key VARCHAR2(512 CHAR) NOT NULL, " +
                $"CONSTRAINT {keysPk} PRIMARY KEY (job_id, object_key))"),
            WrapIdempotentIndexDdl($"CREATE INDEX {keyIndex} ON {keys} (object_key)"),
        ];
    }

    public string GetInsertJobSql(DapperUploadJobStoreOptions options) =>
        $"INSERT INTO {Qualify(options, options.JobsTableName)} " +
        "(job_id, owner_id, upload_mode, status, is_terminal, created_at_utc_ticks, updated_at_utc_ticks, expires_at_utc_ticks, row_version, payload_json) " +
        "VALUES (:JobId, :OwnerId, :UploadMode, :Status, :IsTerminal, :CreatedAtUtcTicks, :UpdatedAtUtcTicks, :ExpiresAtUtcTicks, 1, :PayloadJson)";

    public string GetSelectByIdSql(DapperUploadJobStoreOptions options) =>
        $"SELECT row_version AS \"RowVersion\", payload_json AS \"PayloadJson\" FROM {Qualify(options, options.JobsTableName)} WHERE job_id = :JobId";

    public string GetTransitionJobSql(DapperUploadJobStoreOptions options) =>
        $"UPDATE {Qualify(options, options.JobsTableName)} " +
        "SET status = :Status, is_terminal = :IsTerminal, updated_at_utc_ticks = :UpdatedAtUtcTicks, " +
        "expires_at_utc_ticks = :ExpiresAtUtcTicks, payload_json = :PayloadJson, row_version = row_version + 1 " +
        "WHERE job_id = :JobId AND status = :ExpectedStatus";

    public string GetCasUpdateJobSql(DapperUploadJobStoreOptions options) =>
        $"UPDATE {Qualify(options, options.JobsTableName)} " +
        "SET status = :Status, is_terminal = :IsTerminal, updated_at_utc_ticks = :UpdatedAtUtcTicks, " +
        "expires_at_utc_ticks = :ExpiresAtUtcTicks, payload_json = :PayloadJson, row_version = row_version + 1 " +
        "WHERE job_id = :JobId AND row_version = :ExpectedRowVersion";

    public string GetDeleteJobSql(DapperUploadJobStoreOptions options) =>
        $"DELETE FROM {Qualify(options, options.JobsTableName)} WHERE job_id = :JobId";

    public string GetInsertQuarantineKeySql(DapperUploadJobStoreOptions options) =>
        $"INSERT INTO {Qualify(options, options.QuarantineKeysTableName)} (job_id, object_key) VALUES (:JobId, :ObjectKey)";

    public string GetDeleteQuarantineKeysSql(DapperUploadJobStoreOptions options) =>
        $"DELETE FROM {Qualify(options, options.QuarantineKeysTableName)} WHERE job_id = :JobId";

    public string GetListByStatusSql(DapperUploadJobStoreOptions options) =>
        $"SELECT payload_json FROM {Qualify(options, options.JobsTableName)} " +
        "WHERE status = :Status ORDER BY created_at_utc_ticks ASC FETCH FIRST :Limit ROWS ONLY";

    public string GetListExpiredSql(DapperUploadJobStoreOptions options) =>
        $"SELECT payload_json FROM {Qualify(options, options.JobsTableName)} " +
        "WHERE is_terminal = 0 AND expires_at_utc_ticks IS NOT NULL AND expires_at_utc_ticks <= :CutoffTicks " +
        "ORDER BY expires_at_utc_ticks ASC FETCH FIRST :Limit ROWS ONLY";

    public string GetFindByQuarantineKeySql(DapperUploadJobStoreOptions options) =>
        $"SELECT j.payload_json FROM {Qualify(options, options.JobsTableName)} j " +
        $"INNER JOIN {Qualify(options, options.QuarantineKeysTableName)} k ON k.job_id = j.job_id " +
        "WHERE k.object_key = :ObjectKey AND j.is_terminal = 0 " +
        "ORDER BY j.created_at_utc_ticks DESC FETCH FIRST 1 ROWS ONLY";

    public bool IsDuplicateKeyException(DbException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.ErrorCode == 1
               || exception.Message.Contains("ORA-00001", StringComparison.OrdinalIgnoreCase);
    }

    public SqlMapper.ICustomQueryParameter? CreatePayloadJsonParameter(string payloadJson) =>
        new OracleClobParameter(payloadJson);

    private static string Qualify(
        DapperUploadJobStoreOptions options,
        string identifier) =>
        string.IsNullOrWhiteSpace(options.SchemaName)
            ? $"\"{identifier}\""
            : $"\"{options.SchemaName.Trim()}\".\"{identifier}\"";

    private static string WrapIdempotentDdl(string ddl) =>
        $"BEGIN EXECUTE IMMEDIATE '{ddl}'; EXCEPTION WHEN OTHERS THEN IF SQLCODE != -955 THEN RAISE; END IF; END;";

    private static string WrapIdempotentIndexDdl(string ddl) =>
        $"BEGIN EXECUTE IMMEDIATE '{ddl}'; EXCEPTION WHEN OTHERS THEN IF SQLCODE NOT IN (-955, -1408) THEN RAISE; END IF; END;";

    private sealed class OracleClobParameter(string value) : SqlMapper.ICustomQueryParameter
    {
        private static readonly ConcurrentDictionary<Type, Action<IDbCommand>?> BindByNameSetters = new();
        private static readonly ConcurrentDictionary<Type, Action<IDbDataParameter>?> ClobTypeSetters = new();

        public void AddParameter(
            IDbCommand command,
            string name)
        {
            var setBindByName = BindByNameSetters.GetOrAdd(command.GetType(), BuildBindByNameSetter);
            setBindByName?.Invoke(command);

            var parameter = command.CreateParameter();
            parameter.ParameterName = name;

            var setClobType = ClobTypeSetters.GetOrAdd(parameter.GetType(), BuildClobTypeSetter);
            if (setClobType is not null)
            {
                setClobType(parameter);
            }
            else
            {
                parameter.DbType = DbType.String;
            }

            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        private static Action<IDbCommand>? BuildBindByNameSetter(Type commandType)
        {
            var property = commandType.GetProperty("BindByName", BindingFlags.Instance | BindingFlags.Public);
            if (property?.PropertyType != typeof(bool) || !property.CanWrite)
            {
                return null;
            }

            return cmd => property.SetValue(cmd, true);
        }

        private static Action<IDbDataParameter>? BuildClobTypeSetter(Type parameterType)
        {
            var property = parameterType.GetProperty("OracleDbType", BindingFlags.Instance | BindingFlags.Public);
            if (property is null || !property.CanWrite || !property.PropertyType.IsEnum)
            {
                return null;
            }

            if (!Enum.TryParse(property.PropertyType, "Clob", ignoreCase: false, out var clobEnumValue))
            {
                return null;
            }

            return param => property.SetValue(param, clobEnumValue);
        }
    }
}
