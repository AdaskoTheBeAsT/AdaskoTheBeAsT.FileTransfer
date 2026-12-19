using System.Data;
using System.Diagnostics.CodeAnalysis;

namespace AdaskoTheBeAsT.FileTransfer.JobStore.Dapper.Test;

internal sealed class FakeOracleParameterWithoutClob : IDbDataParameter
{
    public FakeOracleDbTypeWithoutClob OracleDbType { get; set; }

    public byte Precision { get; set; }

    public byte Scale { get; set; }

    public int Size { get; set; }

    public DbType DbType { get; set; }

    public ParameterDirection Direction { get; set; }

    public bool IsNullable => true;

    [AllowNull]
    public string ParameterName { get; set; } = string.Empty;

    [AllowNull]
    public string SourceColumn { get; set; } = string.Empty;

    public DataRowVersion SourceVersion { get; set; }

    public object? Value { get; set; }
}
