using System.Text.RegularExpressions;

namespace AdaskoTheBeAsT.FileTransfer.JobStore.Dapper;

/// <summary>Configuration for <see cref="DapperUploadJobStore"/> table naming, retry limits, and SQL execution.</summary>
public sealed partial class DapperUploadJobStoreOptions
{
    public const string DefaultJobsTableName = "upload_jobs";
    public const string DefaultQuarantineKeysTableName = "upload_job_quarantine_keys";

    /// <summary>Optional database schema name (for example <c>dbo</c> or <c>public</c>). Ignored by SQLite.</summary>
    public string? SchemaName { get; set; }

    /// <summary>Table name storing upload jobs. Defaults to <c>upload_jobs</c>.</summary>
    public string JobsTableName { get; set; } = DefaultJobsTableName;

    /// <summary>Table name indexing quarantine object keys for Mode 3 lookups. Defaults to <c>upload_job_quarantine_keys</c>.</summary>
    public string QuarantineKeysTableName { get; set; } = DefaultQuarantineKeysTableName;

    /// <summary>Maximum optimistic-concurrency CAS retry attempts inside <see cref="DapperUploadJobStore.TryUpdateAsync"/>. Defaults to 16.</summary>
    public int MaxOptimisticConcurrencyRetries { get; set; } = 16;

    /// <summary>Command timeout in seconds for Dapper queries and updates. Defaults to 30 seconds.</summary>
    public int CommandTimeoutSeconds { get; set; } = 30;

    public void Validate()
    {
        ValidateIdentifier(JobsTableName, nameof(JobsTableName));
        ValidateIdentifier(QuarantineKeysTableName, nameof(QuarantineKeysTableName));
        if (!string.IsNullOrWhiteSpace(SchemaName))
        {
            ValidateIdentifier(SchemaName, nameof(SchemaName));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxOptimisticConcurrencyRetries);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxOptimisticConcurrencyRetries, 128);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(CommandTimeoutSeconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(CommandTimeoutSeconds, 600);
    }

    internal DapperUploadJobStoreOptions Clone() => new()
    {
        SchemaName = string.IsNullOrWhiteSpace(SchemaName) ? null : SchemaName.Trim(),
        JobsTableName = JobsTableName.Trim(),
        QuarantineKeysTableName = QuarantineKeysTableName.Trim(),
        MaxOptimisticConcurrencyRetries = MaxOptimisticConcurrencyRetries,
        CommandTimeoutSeconds = CommandTimeoutSeconds,
    };

    private static void ValidateIdentifier(
        string value,
        string paramName)
    {
        if (value is null)
        {
            throw new ArgumentNullException(paramName);
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("SQL identifier cannot be empty or whitespace.", paramName);
        }

        var trimmed = value.Trim();
        if (trimmed.Length > 64 || !SqlIdentifierRegex().IsMatch(trimmed))
        {
            throw new ArgumentException(
                $"SQL identifier '{value}' must match ^[A-Za-z_][A-Za-z0-9_]{{0,63}}$.",
                paramName);
        }
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex SqlIdentifierRegex();
}
