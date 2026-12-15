using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;

namespace AdaskoTheBeAsT.FileTransfer.JobStore.Dapper;

/// <summary>
/// Durable multi-pod <see cref="IUploadJobStore"/> backed by Dapper with row-version optimistic concurrency (CAS),
/// indexed status/expiry queries, and secondary quarantine object-key lookup for Mode 3 storage events.
/// </summary>
public sealed class DapperUploadJobStore : IUploadJobStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly IDapperUploadJobConnectionFactory _connectionFactory;
    private readonly IDapperUploadJobSqlDialect _dialect;
    private readonly DapperUploadJobStoreOptions _options;
    private readonly string _insertJobSql;
    private readonly string _selectByIdSql;
    private readonly string _transitionJobSql;
    private readonly string _casUpdateJobSql;
    private readonly string _deleteJobSql;
    private readonly string _insertQuarantineKeySql;
    private readonly string _deleteQuarantineKeysSql;
    private readonly string _listByStatusSql;
    private readonly string _listExpiredSql;
    private readonly string _findByQuarantineKeySql;

    public DapperUploadJobStore(
        IDapperUploadJobConnectionFactory connectionFactory,
        IDapperUploadJobSqlDialect dialect,
        DapperUploadJobStoreOptions? options = null)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _dialect = dialect ?? throw new ArgumentNullException(nameof(dialect));
        _options = (options ?? new DapperUploadJobStoreOptions()).Clone();
        _options.Validate();

        _insertJobSql = _dialect.GetInsertJobSql(_options);
        _selectByIdSql = _dialect.GetSelectByIdSql(_options);
        _transitionJobSql = _dialect.GetTransitionJobSql(_options);
        _casUpdateJobSql = _dialect.GetCasUpdateJobSql(_options);
        _deleteJobSql = _dialect.GetDeleteJobSql(_options);
        _insertQuarantineKeySql = _dialect.GetInsertQuarantineKeySql(_options);
        _deleteQuarantineKeysSql = _dialect.GetDeleteQuarantineKeysSql(_options);
        _listByStatusSql = _dialect.GetListByStatusSql(_options);
        _listExpiredSql = _dialect.GetListExpiredSql(_options);
        _findByQuarantineKeySql = _dialect.GetFindByQuarantineKeySql(_options);
    }

    public async ValueTask CreateAsync(
        UploadJob job,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        cancellationToken.ThrowIfCancellationRequested();

        var jobIdText = FormatJobId(job.JobId);
        var payloadJson = SerializeJob(job);

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var insertParams = CreateInsertParameters(jobIdText, job, payloadJson);
            var insertCmd = new CommandDefinition(
                _insertJobSql,
                insertParams,
                transaction: transaction,
                commandTimeout: _options.CommandTimeoutSeconds,
                cancellationToken: cancellationToken);
            await connection.ExecuteAsync(insertCmd).ConfigureAwait(false);

            if (!job.IsTerminal)
            {
                await ReplaceQuarantineKeysAsync(connection, transaction, jobIdText, job, cancellationToken)
                    .ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbException dbEx) when (_dialect.IsDuplicateKeyException(dbEx))
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw new InvalidOperationException($"Upload job '{job.JobId}' already exists.", dbEx);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask<UploadJob?> GetAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        var command = new CommandDefinition(
            _selectByIdSql,
            new { JobId = FormatJobId(jobId) },
            commandTimeout: _options.CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var row = await connection.QuerySingleOrDefaultAsync<JobVersionedRow>(command).ConfigureAwait(false);
        return row is null ? null : DeserializeJob(row.PayloadJson);
    }

    public async ValueTask<bool> TryTransitionAsync(
        Guid jobId,
        UploadJobStatus expectedStatus,
        UploadJob updated,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updated);
        cancellationToken.ThrowIfCancellationRequested();

        var jobIdText = FormatJobId(jobId);
        var payloadJson = SerializeJob(updated);

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var updateParams = CreateTransitionParameters(jobIdText, expectedStatus, updated, payloadJson);
            var updateCmd = new CommandDefinition(
                _transitionJobSql,
                updateParams,
                transaction: transaction,
                commandTimeout: _options.CommandTimeoutSeconds,
                cancellationToken: cancellationToken);
            var affected = await connection.ExecuteAsync(updateCmd).ConfigureAwait(false);
            if (affected == 0)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return false;
            }

            await ReplaceQuarantineKeysAsync(connection, transaction, jobIdText, updated, cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask<UploadJob?> TryUpdateAsync(
        Guid jobId,
        Func<UploadJob, UploadJob?> transform,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transform);
        cancellationToken.ThrowIfCancellationRequested();

        var jobIdText = FormatJobId(jobId);

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);

        for (var attempt = 0; attempt < _options.MaxOptimisticConcurrencyRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var selectCmd = new CommandDefinition(
                _selectByIdSql,
                new { JobId = jobIdText },
                commandTimeout: _options.CommandTimeoutSeconds,
                cancellationToken: cancellationToken);
            var row = await connection.QuerySingleOrDefaultAsync<JobVersionedRow>(selectCmd).ConfigureAwait(false);
            if (row is null)
            {
                return null;
            }

            var current = DeserializeJob(row.PayloadJson);
            var next = transform(current);
            if (next is null)
            {
                return null;
            }

            var nextJson = SerializeJob(next);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            try
            {
                var updateParams = CreateCasUpdateParameters(jobIdText, row.RowVersion, next, nextJson);
                var updateCmd = new CommandDefinition(
                    _casUpdateJobSql,
                    updateParams,
                    transaction: transaction,
                    commandTimeout: _options.CommandTimeoutSeconds,
                    cancellationToken: cancellationToken);
                var affected = await connection.ExecuteAsync(updateCmd).ConfigureAwait(false);
                if (affected == 1)
                {
                    await ReplaceQuarantineKeysAsync(connection, transaction, jobIdText, next, cancellationToken)
                        .ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return next;
                }

                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }

        throw new InvalidOperationException(
            $"Optimistic concurrency retry budget ({_options.MaxOptimisticConcurrencyRetries}) exhausted for upload job '{jobId}'.");
    }

    public async ValueTask<IReadOnlyList<UploadJob>> ListByStatusAsync(
        UploadJobStatus status,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        var command = new CommandDefinition(
            _listByStatusSql,
            new
            {
                Status = (int)status,
                Limit = limit,
            },
            commandTimeout: _options.CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var payloads = await connection.QueryAsync<string>(command).ConfigureAwait(false);
        return DeserializeList(payloads);
    }

    public async ValueTask<IReadOnlyList<UploadJob>> ListExpiredAsync(
        DateTimeOffset cutoffUtc,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        var command = new CommandDefinition(
            _listExpiredSql,
            new
            {
                CutoffTicks = cutoffUtc.UtcTicks,
                Limit = limit,
            },
            commandTimeout: _options.CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var payloads = await connection.QueryAsync<string>(command).ConfigureAwait(false);
        return DeserializeList(payloads);
    }

    public async ValueTask<UploadJob?> FindByQuarantineObjectKeyAsync(
        string objectKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(objectKey);

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        var command = new CommandDefinition(
            _findByQuarantineKeySql,
            new { ObjectKey = objectKey.Trim() },
            commandTimeout: _options.CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        var payload = await connection.QuerySingleOrDefaultAsync<string>(command).ConfigureAwait(false);
        return payload is null ? null : DeserializeJob(payload);
    }

    public async ValueTask<bool> DeleteAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var jobIdText = FormatJobId(jobId);

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var deleteKeysCmd = new CommandDefinition(
                _deleteQuarantineKeysSql,
                new { JobId = jobIdText },
                transaction: transaction,
                commandTimeout: _options.CommandTimeoutSeconds,
                cancellationToken: cancellationToken);
            await connection.ExecuteAsync(deleteKeysCmd).ConfigureAwait(false);

            var deleteJobCmd = new CommandDefinition(
                _deleteJobSql,
                new { JobId = jobIdText },
                transaction: transaction,
                commandTimeout: _options.CommandTimeoutSeconds,
                cancellationToken: cancellationToken);
            var affected = await connection.ExecuteAsync(deleteJobCmd).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return affected > 0;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task ReplaceQuarantineKeysAsync(
        DbConnection connection,
        DbTransaction transaction,
        string jobIdText,
        UploadJob job,
        CancellationToken cancellationToken)
    {
        var deleteCmd = new CommandDefinition(
            _deleteQuarantineKeysSql,
            new { JobId = jobIdText },
            transaction: transaction,
            commandTimeout: _options.CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        await connection.ExecuteAsync(deleteCmd).ConfigureAwait(false);

        if (job.IsTerminal || job.Files.Count == 0)
        {
            return;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < job.Files.Count; i++)
        {
            var file = job.Files[i];
            if (!string.IsNullOrWhiteSpace(file.QuarantineReceipt.Id))
            {
                keys.Add(file.QuarantineReceipt.Id.Trim());
            }

            if (!string.IsNullOrWhiteSpace(file.File.Key))
            {
                keys.Add(file.File.Key.Trim());
            }
        }

        foreach (var key in keys)
        {
            var insertKeyCmd = new CommandDefinition(
                _insertQuarantineKeySql,
                new
                {
                    JobId = jobIdText,
                    ObjectKey = key,
                },
                transaction: transaction,
                commandTimeout: _options.CommandTimeoutSeconds,
                cancellationToken: cancellationToken);
            await connection.ExecuteAsync(insertKeyCmd).ConfigureAwait(false);
        }
    }

    private object CreateInsertParameters(
        string jobIdText,
        UploadJob job,
        string payloadJson)
    {
        var isTerminal = job.IsTerminal ? 1 : 0;
        var customPayload = _dialect.CreatePayloadJsonParameter(payloadJson);
        if (customPayload is not null)
        {
            return new
            {
                JobId = jobIdText,
                job.OwnerId,
                UploadMode = (int)job.Mode,
                Status = (int)job.Status,
                IsTerminal = isTerminal,
                CreatedAtUtcTicks = job.CreatedAtUtc.UtcTicks,
                UpdatedAtUtcTicks = job.UpdatedAtUtc.UtcTicks,
                ExpiresAtUtcTicks = job.ExpiresAtUtc?.UtcTicks,
                PayloadJson = customPayload,
            };
        }

        return new
        {
            JobId = jobIdText,
            job.OwnerId,
            UploadMode = (int)job.Mode,
            Status = (int)job.Status,
            IsTerminal = isTerminal,
            CreatedAtUtcTicks = job.CreatedAtUtc.UtcTicks,
            UpdatedAtUtcTicks = job.UpdatedAtUtc.UtcTicks,
            ExpiresAtUtcTicks = job.ExpiresAtUtc?.UtcTicks,
            PayloadJson = payloadJson,
        };
    }

    private object CreateTransitionParameters(
        string jobIdText,
        UploadJobStatus expectedStatus,
        UploadJob updated,
        string payloadJson)
    {
        var isTerminal = updated.IsTerminal ? 1 : 0;
        var customPayload = _dialect.CreatePayloadJsonParameter(payloadJson);
        if (customPayload is not null)
        {
            return new
            {
                Status = (int)updated.Status,
                IsTerminal = isTerminal,
                UpdatedAtUtcTicks = updated.UpdatedAtUtc.UtcTicks,
                ExpiresAtUtcTicks = updated.ExpiresAtUtc?.UtcTicks,
                PayloadJson = customPayload,
                JobId = jobIdText,
                ExpectedStatus = (int)expectedStatus,
            };
        }

        return new
        {
            Status = (int)updated.Status,
            IsTerminal = isTerminal,
            UpdatedAtUtcTicks = updated.UpdatedAtUtc.UtcTicks,
            ExpiresAtUtcTicks = updated.ExpiresAtUtc?.UtcTicks,
            PayloadJson = payloadJson,
            JobId = jobIdText,
            ExpectedStatus = (int)expectedStatus,
        };
    }

    private object CreateCasUpdateParameters(
        string jobIdText,
        long expectedRowVersion,
        UploadJob next,
        string payloadJson)
    {
        var isTerminal = next.IsTerminal ? 1 : 0;
        var customPayload = _dialect.CreatePayloadJsonParameter(payloadJson);
        if (customPayload is not null)
        {
            return new
            {
                Status = (int)next.Status,
                IsTerminal = isTerminal,
                UpdatedAtUtcTicks = next.UpdatedAtUtc.UtcTicks,
                ExpiresAtUtcTicks = next.ExpiresAtUtc?.UtcTicks,
                PayloadJson = customPayload,
                JobId = jobIdText,
                ExpectedRowVersion = expectedRowVersion,
            };
        }

        return new
        {
            Status = (int)next.Status,
            IsTerminal = isTerminal,
            UpdatedAtUtcTicks = next.UpdatedAtUtc.UtcTicks,
            ExpiresAtUtcTicks = next.ExpiresAtUtc?.UtcTicks,
            PayloadJson = payloadJson,
            JobId = jobIdText,
            ExpectedRowVersion = expectedRowVersion,
        };
    }

    private static string FormatJobId(Guid jobId) => jobId.ToString("D");

    private static string SerializeJob(UploadJob job) => JsonSerializer.Serialize(job, SerializerOptions);

    private static UploadJob DeserializeJob(string payloadJson) =>
        JsonSerializer.Deserialize<UploadJob>(payloadJson, SerializerOptions)
        ?? throw new InvalidDataException("Persisted upload job payload deserialized to null.");

    private static List<UploadJob> DeserializeList(IEnumerable<string> payloads)
    {
        var results = new List<UploadJob>();
        foreach (var payload in payloads)
        {
            results.Add(DeserializeJob(payload));
        }

        return results;
    }

    internal sealed class JobVersionedRow
    {
        public long RowVersion { get; init; }

        public string PayloadJson { get; init; } = string.Empty;
    }
}
