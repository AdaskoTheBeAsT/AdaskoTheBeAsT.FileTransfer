using Dapper;

namespace AdaskoTheBeAsT.FileTransfer.JobStore.Dapper;

/// <summary>Executes idempotent DDL statements to create the tables and indexes required by <see cref="DapperUploadJobStore"/>.</summary>
public sealed class DapperUploadJobSchemaInitializer
{
    private readonly IDapperUploadJobConnectionFactory _connectionFactory;
    private readonly IDapperUploadJobSqlDialect _dialect;
    private readonly DapperUploadJobStoreOptions _options;

    public DapperUploadJobSchemaInitializer(
        IDapperUploadJobConnectionFactory connectionFactory,
        IDapperUploadJobSqlDialect dialect,
        DapperUploadJobStoreOptions? options = null)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _dialect = dialect ?? throw new ArgumentNullException(nameof(dialect));
        _options = (options ?? new DapperUploadJobStoreOptions()).Clone();
        _options.Validate();
    }

    public async Task EnsureSchemaAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        var statements = _dialect.GetSchemaDdlStatements(_options);
        for (var i = 0; i < statements.Count; i++)
        {
            var command = new CommandDefinition(
                statements[i],
                commandTimeout: _options.CommandTimeoutSeconds,
                cancellationToken: cancellationToken);
            await connection.ExecuteAsync(command).ConfigureAwait(false);
        }
    }
}
