using System.Data.Common;
using Dapper;

namespace AdaskoTheBeAsT.FileTransfer.JobStore.Dapper.Test;

internal sealed class SqliteWithCustomPayloadDialect : IDapperUploadJobSqlDialect
{
    private static readonly SqliteDapperUploadJobSqlDialect Inner = SqliteDapperUploadJobSqlDialect.Instance;

    public string DialectName => "sqlite-custom-payload";

    public IReadOnlyList<string> GetSchemaDdlStatements(DapperUploadJobStoreOptions options) =>
        Inner.GetSchemaDdlStatements(options);

    public string GetInsertJobSql(DapperUploadJobStoreOptions options) => Inner.GetInsertJobSql(options);

    public string GetSelectByIdSql(DapperUploadJobStoreOptions options) => Inner.GetSelectByIdSql(options);

    public string GetTransitionJobSql(DapperUploadJobStoreOptions options) => Inner.GetTransitionJobSql(options);

    public string GetCasUpdateJobSql(DapperUploadJobStoreOptions options) => Inner.GetCasUpdateJobSql(options);

    public string GetDeleteJobSql(DapperUploadJobStoreOptions options) => Inner.GetDeleteJobSql(options);

    public string GetInsertQuarantineKeySql(DapperUploadJobStoreOptions options) =>
        Inner.GetInsertQuarantineKeySql(options);

    public string GetDeleteQuarantineKeysSql(DapperUploadJobStoreOptions options) =>
        Inner.GetDeleteQuarantineKeysSql(options);

    public string GetListByStatusSql(DapperUploadJobStoreOptions options) => Inner.GetListByStatusSql(options);

    public string GetListExpiredSql(DapperUploadJobStoreOptions options) => Inner.GetListExpiredSql(options);

    public string GetFindByQuarantineKeySql(DapperUploadJobStoreOptions options) =>
        Inner.GetFindByQuarantineKeySql(options);

    public bool IsDuplicateKeyException(DbException exception) => Inner.IsDuplicateKeyException(exception);

    public SqlMapper.ICustomQueryParameter? CreatePayloadJsonParameter(string payloadJson) =>
        OracleDapperUploadJobSqlDialect.Instance.CreatePayloadJsonParameter(payloadJson);
}
