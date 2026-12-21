using System.Data;
using System.Diagnostics.CodeAnalysis;

namespace AdaskoTheBeAsT.FileTransfer.JobStore.Dapper.Test;

internal sealed class FakeOracleCommand(Func<IDbDataParameter>? parameterFactory = null) : IDbCommand
{
    public bool BindByName { get; set; }

    [AllowNull]
    public string CommandText { get; set; } = string.Empty;

    public int CommandTimeout { get; set; }

    public CommandType CommandType { get; set; }

    public IDbConnection? Connection { get; set; }

    public IDataParameterCollection Parameters { get; } = new FakeOracleParameterCollection();

    public IDbTransaction? Transaction { get; set; }

    public UpdateRowSource UpdatedRowSource { get; set; }

    public void Cancel()
    {
    }

    public IDbDataParameter CreateParameter() => parameterFactory?.Invoke() ?? new FakeOracleParameter();

    public void Dispose()
    {
    }

    public int ExecuteNonQuery() => 0;

    public IDataReader ExecuteReader() => throw new NotSupportedException();

    public IDataReader ExecuteReader(CommandBehavior behavior) => throw new NotSupportedException();

    public object? ExecuteScalar() => null;

    public void Prepare()
    {
    }
}
