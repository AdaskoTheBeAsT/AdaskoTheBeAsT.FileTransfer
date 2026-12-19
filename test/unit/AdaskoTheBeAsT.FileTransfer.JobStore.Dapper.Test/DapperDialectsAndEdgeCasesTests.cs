using Microsoft.Data.Sqlite;

namespace AdaskoTheBeAsT.FileTransfer.JobStore.Dapper.Test;

public sealed class DapperDialectsAndEdgeCasesTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "ft-dapper-cov-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // Ignore transient file lock on teardown.
            }
        }
    }

    [Fact]
    public void AllSqlDialectsGenerateDdlDmlAndDetectDuplicateKeyExceptions()
    {
        var defaultOptions = new DapperUploadJobStoreOptions();
        var schemaOptions = new DapperUploadJobStoreOptions
        {
            SchemaName = "custom_schema",
            JobsTableName = "custom_upload_jobs_with_a_very_long_table_name_for_mysql_index_x",
            QuarantineKeysTableName = "custom_quarantine_keys_with_a_very_long_table_name_for_mysql_idx",
        };
        schemaOptions.Validate();

        IDapperUploadJobSqlDialect[] dialects =
        [
            SqliteDapperUploadJobSqlDialect.Instance,
            SqlServerDapperUploadJobSqlDialect.Instance,
            PostgreSqlDapperUploadJobSqlDialect.Instance,
            MySqlDapperUploadJobSqlDialect.Instance,
            OracleDapperUploadJobSqlDialect.Instance,
        ];

        var expectedNames = new[] { "sqlite", "sqlserver", "postgresql", "mysql", "oracle" };

        for (var i = 0; i < dialects.Length; i++)
        {
            var dialect = dialects[i];
            dialect.DialectName.Should().Be(expectedNames[i]);

            foreach (var opts in new[] { defaultOptions, schemaOptions })
            {
                dialect.GetSchemaDdlStatements(opts).Should().NotBeEmpty();
                dialect.GetInsertJobSql(opts).Should().Contain(opts.JobsTableName);
                dialect.GetSelectByIdSql(opts).Should().Contain(opts.JobsTableName);
                dialect.GetTransitionJobSql(opts).Should().Contain(opts.JobsTableName);
                dialect.GetCasUpdateJobSql(opts).Should().Contain(opts.JobsTableName);
                dialect.GetDeleteJobSql(opts).Should().Contain(opts.JobsTableName);
                dialect.GetInsertQuarantineKeySql(opts).Should().Contain(opts.QuarantineKeysTableName);
                dialect.GetDeleteQuarantineKeysSql(opts).Should().Contain(opts.QuarantineKeysTableName);
                dialect.GetListByStatusSql(opts).Should().Contain(opts.JobsTableName);
                dialect.GetListExpiredSql(opts).Should().Contain(opts.JobsTableName);
                dialect.GetFindByQuarantineKeySql(opts).Should().Contain(opts.QuarantineKeysTableName);
            }

            Action nullDup = () => dialect.IsDuplicateKeyException(null!);
            nullDup.Should().ThrowExactly<ArgumentNullException>();
            dialect.IsDuplicateKeyException(new FakeDbException("unrelated error")).Should().BeFalse();
        }

        // SQLite duplicate detection branches
        SqliteDapperUploadJobSqlDialect.Instance.IsDuplicateKeyException(new FakeDbException("err", errorCode: 19)).Should().BeTrue();
        SqliteDapperUploadJobSqlDialect.Instance.IsDuplicateKeyException(new FakeDbException("UNIQUE constraint failed: t.id")).Should().BeTrue();
        SqliteDapperUploadJobSqlDialect.Instance.IsDuplicateKeyException(new FakeDbException("PRIMARY KEY constraint failed")).Should().BeTrue();
        ((IDapperUploadJobSqlDialect)SqliteDapperUploadJobSqlDialect.Instance).CreatePayloadJsonParameter("{}").Should().BeNull();

        // SQL Server duplicate detection branches
        SqlServerDapperUploadJobSqlDialect.Instance.IsDuplicateKeyException(new FakeDbException("Violation of PRIMARY KEY constraint")).Should().BeTrue();
        SqlServerDapperUploadJobSqlDialect.Instance.IsDuplicateKeyException(new FakeDbException("Violation of UNIQUE KEY constraint")).Should().BeTrue();
        SqlServerDapperUploadJobSqlDialect.Instance.IsDuplicateKeyException(new FakeDbException("Cannot insert duplicate key row")).Should().BeTrue();

        // PostgreSQL duplicate detection branches
        PostgreSqlDapperUploadJobSqlDialect.Instance.IsDuplicateKeyException(new FakeDbException("err", sqlState: "23505")).Should().BeTrue();
        PostgreSqlDapperUploadJobSqlDialect.Instance.IsDuplicateKeyException(new FakeDbException("duplicate key value violates unique constraint")).Should().BeTrue();

        // MySQL duplicate detection branches
        MySqlDapperUploadJobSqlDialect.Instance.IsDuplicateKeyException(new FakeDbException("err", errorCode: 1062)).Should().BeTrue();
        MySqlDapperUploadJobSqlDialect.Instance.IsDuplicateKeyException(new FakeDbException("Duplicate entry '1' for key")).Should().BeTrue();
        MySqlDapperUploadJobSqlDialect.Instance.IsDuplicateKeyException(new FakeDbException("PRIMARY key error", sqlState: "23000")).Should().BeTrue();

        // Oracle duplicate detection + OracleClobParameter reflection setters
        OracleDapperUploadJobSqlDialect.Instance.IsDuplicateKeyException(new FakeDbException("err", errorCode: 1)).Should().BeTrue();
        OracleDapperUploadJobSqlDialect.Instance.IsDuplicateKeyException(new FakeDbException("ORA-00001: unique constraint violated")).Should().BeTrue();

        var clobParam = OracleDapperUploadJobSqlDialect.Instance.CreatePayloadJsonParameter("{\"k\":\"v\"}");
        clobParam.Should().NotBeNull();
        using var fakeOracleCmd = new FakeOracleCommand();
        clobParam.AddParameter(fakeOracleCmd, "PayloadJson");
        fakeOracleCmd.BindByName.Should().BeTrue();
        fakeOracleCmd.Parameters.Count.Should().Be(1);
        var added = fakeOracleCmd.Parameters[0].Should().BeOfType<FakeOracleParameter>().Subject;
        added.OracleDbType.Should().Be(FakeOracleDbType.Clob);
        added.Value.Should().Be("{\"k\":\"v\"}");
    }

    [Fact]
    public async Task CustomPayloadParameterExecutesCreateTransitionAndCasUpdateAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);
        var connStr = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_root, "custom-payload.db"),
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();

        var factory = new DelegateDapperUploadJobConnectionFactory(() => new SqliteConnection(connStr));
        var dialect = new SqliteWithCustomPayloadDialect();
        var initializer = new DapperUploadJobSchemaInitializer(factory, dialect);
        await initializer.EnsureSchemaAsync(ct);

        var store = new DapperUploadJobStore(factory, dialect);
        var now = DateTimeOffset.UtcNow;
        var jobId = Guid.NewGuid();
        var job = new UploadJob
        {
            JobId = jobId,
            OwnerId = "alice",
            Mode = UploadJobMode.DeferredWorker,
            Status = UploadJobStatus.PendingScan,
            PipelineName = "default",
            QuarantineTargetName = "q",
            DestinationTargetName = "d",
            Files = [],
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            ExpiresAtUtc = now.AddHours(1),
        };

        await store.CreateAsync(job, ct);

        var transitioned = await store.TryTransitionAsync(
            jobId,
            UploadJobStatus.PendingScan,
            job with { Status = UploadJobStatus.Scanning, UpdatedAtUtc = now.AddSeconds(1) },
            ct);
        transitioned.Should().BeTrue();

        var casUpdated = await store.TryUpdateAsync(
            jobId,
            current => current with { Status = UploadJobStatus.Completed, UpdatedAtUtc = now.AddSeconds(2) },
            ct);
        casUpdated.Should().NotBeNull();
        casUpdated.Status.Should().Be(UploadJobStatus.Completed);
    }

    [Fact]
    public void OptionsValidationAndConstructorGuardsThrowOnInvalidInputs()
    {
        var factory = new DelegateDapperUploadJobConnectionFactory(() => new SqliteConnection("Data Source=:memory:"));
        var dialect = SqliteDapperUploadJobSqlDialect.Instance;

        Action nullConnFactory = () => _ = new DapperUploadJobStore(null!, dialect);
        Action nullDialect = () => _ = new DapperUploadJobStore(factory, null!);
        Action initNullFactory = () => _ = new DapperUploadJobSchemaInitializer(null!, dialect);
        Action initNullDialect = () => _ = new DapperUploadJobSchemaInitializer(factory, null!);

        nullConnFactory.Should().ThrowExactly<ArgumentNullException>();
        nullDialect.Should().ThrowExactly<ArgumentNullException>();
        initNullFactory.Should().ThrowExactly<ArgumentNullException>();
        initNullDialect.Should().ThrowExactly<ArgumentNullException>();

        Action nullTable = () => new DapperUploadJobStoreOptions { JobsTableName = null! }.Validate();
        Action blankTable = () => new DapperUploadJobStoreOptions { JobsTableName = "   " }.Validate();
        Action badChars = () => new DapperUploadJobStoreOptions { JobsTableName = "jobs; DROP TABLE x" }.Validate();
        Action tooLong = () => new DapperUploadJobStoreOptions { JobsTableName = new string('a', 65) }.Validate();
        Action badSchema = () => new DapperUploadJobStoreOptions { SchemaName = "1bad" }.Validate();
        Action badRetries = () => new DapperUploadJobStoreOptions { MaxOptimisticConcurrencyRetries = 0 }.Validate();
        Action badTimeout = () => new DapperUploadJobStoreOptions { CommandTimeoutSeconds = 601 }.Validate();

        nullTable.Should().ThrowExactly<ArgumentNullException>();
        blankTable.Should().ThrowExactly<ArgumentException>();
        badChars.Should().ThrowExactly<ArgumentException>();
        tooLong.Should().ThrowExactly<ArgumentException>();
        badSchema.Should().ThrowExactly<ArgumentException>();
        badRetries.Should().ThrowExactly<ArgumentOutOfRangeException>();
        badTimeout.Should().ThrowExactly<ArgumentOutOfRangeException>();
    }
}
