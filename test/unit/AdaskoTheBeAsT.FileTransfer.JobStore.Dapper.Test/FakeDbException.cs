using System.Data.Common;

namespace AdaskoTheBeAsT.FileTransfer.JobStore.Dapper.Test;

internal sealed class FakeDbException(
    string message,
    int errorCode = 0,
    string? sqlState = null) : DbException(message, errorCode)
{
    public override string? SqlState { get; } = sqlState;
}
