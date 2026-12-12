using System.Data;
using System.Data.Common;

namespace AdaskoTheBeAsT.FileTransfer.JobStore.Dapper;

/// <summary>Opens ADO.NET <see cref="DbConnection"/> instances for <see cref="DapperUploadJobStore"/>.</summary>
public interface IDapperUploadJobConnectionFactory
{
    ValueTask<DbConnection> OpenConnectionAsync(CancellationToken cancellationToken = default);
}

/// <summary>Delegate-backed <see cref="IDapperUploadJobConnectionFactory"/> wrapping any ADO.NET <see cref="DbConnection"/> factory.</summary>
public sealed class DelegateDapperUploadJobConnectionFactory(
    Func<DbConnection> connectionFactory) : IDapperUploadJobConnectionFactory
{
    private readonly Func<DbConnection> _connectionFactory =
        connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));

    public async ValueTask<DbConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
    {
        var connection = _connectionFactory()
                         ?? throw new InvalidOperationException("The database connection factory returned null.");
        try
        {
            if (connection.State != ConnectionState.Open)
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            }

            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
