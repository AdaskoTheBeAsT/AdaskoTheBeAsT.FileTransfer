namespace AdaskoTheBeAsT.FileTransfer.JobStore.Dapper.Test;

public sealed class DapperOracleNoClobCoverageTests
{
    [Fact]
    public void OracleClobParameterHandlesOracleDbTypeEnumWithoutClobMember()
    {
        var clobParam = OracleDapperUploadJobSqlDialect.Instance.CreatePayloadJsonParameter("{\"a\":1}");
        clobParam.Should().NotBeNull();

        using var cmd = new FakeOracleCommand(() => new FakeOracleParameterWithoutClob());
        clobParam.AddParameter(cmd, "PayloadJson");
        cmd.Parameters.Count.Should().Be(1);
        var added = cmd.Parameters[0].Should().BeOfType<FakeOracleParameterWithoutClob>().Subject;
        added.Value.Should().Be("{\"a\":1}");
        added.OracleDbType.Should().Be(default(FakeOracleDbTypeWithoutClob));
    }
}
