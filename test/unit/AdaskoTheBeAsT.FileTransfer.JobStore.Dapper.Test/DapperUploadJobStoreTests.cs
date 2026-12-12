using System.Collections.ObjectModel;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.JobStore.Dapper.Test;

public sealed class DapperUploadJobStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ft-dapper-store-{Guid.NewGuid():N}");
    private readonly string _dbPath;
    private readonly string _connectionString;

    public DapperUploadJobStoreTests()
    {
        Directory.CreateDirectory(_root);
        _dbPath = Path.Combine(_root, "upload-jobs.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
            DefaultTimeout = 5,
        }.ToString();
    }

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
                // Ignore transient file lock cleanup errors on Windows test teardown.
            }
        }
    }

    [Fact]
    public async Task EnsureSchema_IsIdempotent_AndCrudRoundTripsCompleteJobGraphAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await CreateInitializedStoreAsync(ct);

        var job = CreateSampleJob(
            mode: UploadJobMode.CloudAsync,
            status: UploadJobStatus.PendingScan,
            quarantineReceiptId: "quarantine/batch-1/doc.pdf",
            fileKey: "uploads/doc.pdf",
            expectedEngineCount: 2,
            promotionMode: UploadPromotionMode.TagInPlace);

        await store.CreateAsync(job, ct);
        var loaded = await store.GetAsync(job.JobId, ct);

        loaded.Should().NotBeNull();
        loaded!.JobId.Should().Be(job.JobId);
        loaded.OwnerId.Should().Be(job.OwnerId);
        loaded.Mode.Should().Be(UploadJobMode.CloudAsync);
        loaded.Status.Should().Be(UploadJobStatus.PendingScan);
        loaded.ExpectedEngineCount.Should().Be(2);
        loaded.PromotionMode.Should().Be(UploadPromotionMode.TagInPlace);
        loaded.Fields.Should().ContainSingle(f => f.Name == "category" && f.Value == "invoice");
        loaded.Files.Should().ContainSingle();
        loaded.Files[0].File.Sha256.Should().Be(job.Files[0].File.Sha256);
        loaded.Files[0].QuarantineReceipt.Id.Should().Be("quarantine/batch-1/doc.pdf");

        // Re-running DDL initialization must remain idempotent and preserve persisted rows.
        var initializer = new DapperUploadJobSchemaInitializer(
            new DelegateDapperUploadJobConnectionFactory(() => new SqliteConnection(_connectionString)),
            SqliteDapperUploadJobSqlDialect.Instance);
        await initializer.EnsureSchemaAsync(ct);
        (await store.GetAsync(job.JobId, ct)).Should().NotBeNull();

        (await store.DeleteAsync(job.JobId, ct)).Should().BeTrue();
        (await store.DeleteAsync(job.JobId, ct)).Should().BeFalse();
        (await store.GetAsync(job.JobId, ct)).Should().BeNull();
    }

    [Fact]
    public async Task CreateAsync_RejectsDuplicateJobIdAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await CreateInitializedStoreAsync(ct);
        var job = CreateSampleJob();

        await store.CreateAsync(job, ct);

        Func<Task> duplicate = async () => await store.CreateAsync(job, ct);
        await duplicate.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage($"*{job.JobId}*already exists*");
    }

    [Fact]
    public async Task TryTransitionAsync_EnforcesExpectedStatusCompareAndSwapAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await CreateInitializedStoreAsync(ct);
        var job = CreateSampleJob(status: UploadJobStatus.PendingScan);
        await store.CreateAsync(job, ct);

        var wrongExpected = job with
        {
            Status = UploadJobStatus.Promoting,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
        };
        (await store.TryTransitionAsync(job.JobId, UploadJobStatus.Scanning, wrongExpected, ct)).Should().BeFalse();

        var scanning = job with
        {
            Status = UploadJobStatus.Scanning,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
        };
        (await store.TryTransitionAsync(job.JobId, UploadJobStatus.PendingScan, scanning, ct)).Should().BeTrue();

        // Second racer attempting the same PendingScan -> Scanning transition loses.
        (await store.TryTransitionAsync(job.JobId, UploadJobStatus.PendingScan, scanning, ct)).Should().BeFalse();

        var persisted = await store.GetAsync(job.JobId, ct);
        persisted!.Status.Should().Be(UploadJobStatus.Scanning);
    }

    [Fact]
    public async Task TryUpdateAsync_HandlesConcurrentMultiEngineQuorumUpdatesViaRowVersionCasAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await CreateInitializedStoreAsync(ct);
        var job = CreateSampleJob(status: UploadJobStatus.Scanning, expectedEngineCount: 6);
        await store.CreateAsync(job, ct);

        string[] engines = ["clamav", "yarax", "defender", "crowdstrike", "sophos", "custom"];

        var tasks = engines.Select(engine => Task.Run(
            async () =>
            {
                var updated = await store.TryUpdateAsync(
                    job.JobId,
                    current =>
                    {
                        var file = current.Files[0];
                        var verdicts = file.EngineVerdicts is null
                            ? new Dictionary<string, ScanVerdict>(StringComparer.OrdinalIgnoreCase)
                            : new Dictionary<string, ScanVerdict>(
                                file.EngineVerdicts,
                                StringComparer.OrdinalIgnoreCase);
                        verdicts[engine] = ScanVerdict.Clean;

                        var updatedFile = file with
                        {
                            EngineVerdicts = new ReadOnlyDictionary<string, ScanVerdict>(verdicts),
                            Verdict = verdicts.Count >= current.ExpectedEngineCount ? ScanVerdict.Clean : file.Verdict,
                        };

                        return current with
                        {
                            Files = [updatedFile],
                            Status = verdicts.Count >= current.ExpectedEngineCount
                                ? UploadJobStatus.Promoting
                                : UploadJobStatus.Scanning,
                            UpdatedAtUtc = DateTimeOffset.UtcNow,
                        };
                    },
                    ct);
                updated.Should().NotBeNull();
            },
            ct));

        await Task.WhenAll(tasks);

        var finalJob = await store.GetAsync(job.JobId, ct);
        finalJob.Should().NotBeNull();
        finalJob!.Status.Should().Be(UploadJobStatus.Promoting);
        finalJob.Files[0].Verdict.Should().Be(ScanVerdict.Clean);
        finalJob.Files[0].EngineVerdicts.Should().NotBeNull();
        finalJob.Files[0].EngineVerdicts!.Count.Should().Be(engines.Length);
        finalJob.Files[0].EngineVerdicts!.Keys.Should().BeEquivalentTo(engines);
    }

    [Fact]
    public async Task TryUpdateAsync_ReturnsNullWhenJobMissingOrTransformReturnsNullAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await CreateInitializedStoreAsync(ct);
        var job = CreateSampleJob(status: UploadJobStatus.PendingScan);
        await store.CreateAsync(job, ct);

        (await store.TryUpdateAsync(Guid.NewGuid(), j => j, ct)).Should().BeNull();
        (await store.TryUpdateAsync(job.JobId, _ => null, ct)).Should().BeNull();
    }

    [Fact]
    public async Task QueryMethods_ListByStatus_ListExpired_AndFindByQuarantineObjectKeyAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await CreateInitializedStoreAsync(ct);
        var now = new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

        var pendingOld = CreateSampleJob(
            status: UploadJobStatus.PendingScan,
            createdAt: now.AddMinutes(-30),
            expiresAt: now.AddMinutes(-5),
            quarantineReceiptId: "q/old-key",
            fileKey: "f/old-key");
        var pendingNew = CreateSampleJob(
            status: UploadJobStatus.PendingScan,
            createdAt: now.AddMinutes(-10),
            expiresAt: now.AddMinutes(30),
            quarantineReceiptId: "q/new-key",
            fileKey: "f/new-key");
        var terminalExpired = CreateSampleJob(
            status: UploadJobStatus.Completed,
            createdAt: now.AddMinutes(-40),
            expiresAt: now.AddMinutes(-20),
            quarantineReceiptId: "q/done-key",
            fileKey: "f/done-key");

        await store.CreateAsync(pendingOld, ct);
        await store.CreateAsync(pendingNew, ct);
        await store.CreateAsync(terminalExpired, ct);

        var pending = await store.ListByStatusAsync(UploadJobStatus.PendingScan, limit: 10, ct);
        pending.Select(j => j.JobId).Should().Equal(pendingOld.JobId, pendingNew.JobId);

        var limited = await store.ListByStatusAsync(UploadJobStatus.PendingScan, limit: 1, ct);
        limited.Select(j => j.JobId).Should().Equal(pendingOld.JobId);

        var expired = await store.ListExpiredAsync(now, limit: 10, ct);
        expired.Select(j => j.JobId).Should().Equal(pendingOld.JobId);

        (await store.FindByQuarantineObjectKeyAsync("q/new-key", ct))!.JobId.Should().Be(pendingNew.JobId);
        (await store.FindByQuarantineObjectKeyAsync("f/new-key", ct))!.JobId.Should().Be(pendingNew.JobId);
        (await store.FindByQuarantineObjectKeyAsync("q/done-key", ct)).Should().BeNull();

        // Transitioning pendingNew to Completed removes its quarantine key index entries.
        var completedNew = pendingNew with
        {
            Status = UploadJobStatus.Completed,
            UpdatedAtUtc = now,
        };
        (await store.TryTransitionAsync(pendingNew.JobId, UploadJobStatus.PendingScan, completedNew, ct)).Should()
            .BeTrue();
        (await store.FindByQuarantineObjectKeyAsync("q/new-key", ct)).Should().BeNull();
    }

    [Fact]
    public void OptionsValidation_AndDialects_EmitExpectedQualifiedSql()
    {
        var invalidOptions = new DapperUploadJobStoreOptions { JobsTableName = "upload_jobs; DROP TABLE users" };
        Action validate = () => invalidOptions.Validate();
        validate.Should().Throw<ArgumentException>();

        var custom = new DapperUploadJobStoreOptions
        {
            SchemaName = "filetransfer",
            JobsTableName = "ft_jobs",
            QuarantineKeysTableName = "ft_qkeys",
        };
        custom.Validate();

        var sqlServerDdl = SqlServerDapperUploadJobSqlDialect.Instance.GetSchemaDdlStatements(custom);
        sqlServerDdl.Should().HaveCount(2);
        sqlServerDdl[0].Should().Contain("[filetransfer].[ft_jobs]");
        SqlServerDapperUploadJobSqlDialect.Instance.GetListByStatusSql(custom).Should().Contain("SELECT TOP (@Limit)");
        SqlServerDapperUploadJobSqlDialect.Instance.GetCasUpdateJobSql(custom).Should()
            .Contain("WHERE job_id = @JobId AND row_version = @ExpectedRowVersion");

        var pgDdl = PostgreSqlDapperUploadJobSqlDialect.Instance.GetSchemaDdlStatements(custom);
        pgDdl.Should().HaveCount(5);
        pgDdl[0].Should().Contain("\"filetransfer\".\"ft_jobs\"");
        PostgreSqlDapperUploadJobSqlDialect.Instance.GetListExpiredSql(custom).Should().Contain("LIMIT @Limit");

        var mySqlDdl = MySqlDapperUploadJobSqlDialect.Instance.GetSchemaDdlStatements(custom);
        mySqlDdl.Should().HaveCount(2);
        mySqlDdl[0].Should().Contain("`filetransfer`.`ft_jobs`");
        mySqlDdl[0].Should().Contain("INDEX `ix_ft_jobs_status`");
        mySqlDdl[0].Should().Contain("LONGTEXT NOT NULL");
        mySqlDdl[1].Should().Contain("COLLATE utf8mb4_bin");
        MySqlDapperUploadJobSqlDialect.Instance.GetListByStatusSql(custom).Should().Contain("LIMIT @Limit");
        MySqlDapperUploadJobSqlDialect.Instance.GetCasUpdateJobSql(custom).Should()
            .Contain("WHERE job_id = @JobId AND row_version = @ExpectedRowVersion");
        MySqlDapperUploadJobSqlDialect.Instance.IsDuplicateKeyException(
            new FakeDbException("Duplicate entry 'abc' for key 'PRIMARY'", 1062, "23000")).Should().BeTrue();
        MySqlDapperUploadJobSqlDialect.Instance.IsDuplicateKeyException(
            new FakeDbException("Cannot add or update a child row", 1452, "23000")).Should().BeFalse();

        var oracleDdl = OracleDapperUploadJobSqlDialect.Instance.GetSchemaDdlStatements(custom);
        oracleDdl.Should().HaveCount(5);
        oracleDdl[0].Should().Contain("\"filetransfer\".\"ft_jobs\"");
        oracleDdl[0].Should().Contain("upload_mode NUMBER(10) NOT NULL");
        oracleDdl[0].Should().Contain("row_version NUMBER(18) DEFAULT 1 NOT NULL");
        oracleDdl[0].Should().Contain("payload_json CLOB NOT NULL");
        oracleDdl[0].Should().Contain("SQLCODE != -955");
        oracleDdl[1].Should().Contain("SQLCODE NOT IN (-955, -1408)");
        OracleDapperUploadJobSqlDialect.Instance.GetInsertJobSql(custom).Should()
            .Contain(":JobId")
            .And.Contain(":UploadMode")
            .And.NotContain(":Mode")
            .And.NotContain("@")
            .And.NotEndWith(";");
        OracleDapperUploadJobSqlDialect.Instance.GetSelectByIdSql(custom).Should()
            .Contain("AS \"RowVersion\"")
            .And.Contain("WHERE job_id = :JobId");
        OracleDapperUploadJobSqlDialect.Instance.GetCasUpdateJobSql(custom).Should()
            .Contain("WHERE job_id = :JobId AND row_version = :ExpectedRowVersion")
            .And.NotEndWith(";");
        OracleDapperUploadJobSqlDialect.Instance.GetListByStatusSql(custom).Should()
            .Contain("FETCH FIRST :Limit ROWS ONLY");
        OracleDapperUploadJobSqlDialect.Instance.GetFindByQuarantineKeySql(custom).Should()
            .Contain("FETCH FIRST 1 ROWS ONLY");
        OracleDapperUploadJobSqlDialect.Instance.IsDuplicateKeyException(
            new FakeDbException("ORA-00001: unique constraint (APP.SYS_C001) violated", 1, null)).Should().BeTrue();
        OracleDapperUploadJobSqlDialect.Instance.IsDuplicateKeyException(
            new FakeDbException("ORA-00942: table or view does not exist", 942, null)).Should().BeFalse();
    }

    [Fact]
    public void OracleDialect_CreatePayloadJsonParameter_ConfiguresBindByNameAndClobWithoutNegativeSize()
    {
        IDapperUploadJobSqlDialect[] defaultDialects =
        [
            SqliteDapperUploadJobSqlDialect.Instance,
            SqlServerDapperUploadJobSqlDialect.Instance,
            PostgreSqlDapperUploadJobSqlDialect.Instance,
            MySqlDapperUploadJobSqlDialect.Instance,
        ];
        foreach (var dialect in defaultDialects)
        {
            dialect.CreatePayloadJsonParameter("{}").Should().BeNull();
        }

        var largePayload = new string('A', 40_000);
        var customParam = OracleDapperUploadJobSqlDialect.Instance.CreatePayloadJsonParameter(largePayload);
        customParam.Should().NotBeNull();

        using var fakeOracleCommand = new FakeOracleCommand();
        customParam!.AddParameter(fakeOracleCommand, "PayloadJson");

        fakeOracleCommand.BindByName.Should().BeTrue();
        fakeOracleCommand.Parameters.Count.Should().Be(1);
        var added = (FakeOracleParameter)fakeOracleCommand.Parameters[0]!;
        added.ParameterName.Should().Be("PayloadJson");
        added.OracleDbType.Should().Be(FakeOracleDbType.Clob);
        added.Size.Should().Be(0);
        added.Value.Should().Be(largePayload);

        using var sqliteCommand = new SqliteCommand();
        customParam.AddParameter(sqliteCommand, "PayloadJson");
        sqliteCommand.Parameters.Count.Should().Be(1);
        sqliteCommand.Parameters[0].DbType.Should().Be(System.Data.DbType.String);
        sqliteCommand.Parameters[0].Value.Should().Be(largePayload);
    }

    private enum FakeOracleDbType
    {
        Varchar2 = 0,
        Clob = 105,
    }

    private sealed class FakeOracleCommand : System.Data.Common.DbCommand
    {
        private readonly FakeParameterCollection _parameters = new();

        public bool BindByName { get; set; }

        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string CommandText { get; set; } = string.Empty;

        public override int CommandTimeout { get; set; }

        public override System.Data.CommandType CommandType { get; set; }

        public override bool DesignTimeVisible { get; set; }

        public override System.Data.UpdateRowSource UpdatedRowSource { get; set; }

        protected override System.Data.Common.DbConnection? DbConnection { get; set; }

        protected override System.Data.Common.DbParameterCollection DbParameterCollection => _parameters;

        protected override System.Data.Common.DbTransaction? DbTransaction { get; set; }

        public override void Cancel()
        {
        }

        public override int ExecuteNonQuery() => 0;

        public override object? ExecuteScalar() => null;

        public override void Prepare()
        {
        }

        protected override System.Data.Common.DbParameter CreateDbParameter() => new FakeOracleParameter();

        protected override System.Data.Common.DbDataReader ExecuteDbDataReader(System.Data.CommandBehavior behavior) =>
            throw new NotSupportedException();
    }

    private sealed class FakeOracleParameter : System.Data.Common.DbParameter
    {
        private int _size;

        public FakeOracleDbType OracleDbType { get; set; }

        public override System.Data.DbType DbType { get; set; }

        public override System.Data.ParameterDirection Direction { get; set; }

        public override bool IsNullable { get; set; }

        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string ParameterName { get; set; } = string.Empty;

        public override int Size
        {
            get => _size;
            set
            {
                ArgumentOutOfRangeException.ThrowIfNegative(value);
                _size = value;
            }
        }

        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string SourceColumn { get; set; } = string.Empty;

        public override bool SourceColumnNullMapping { get; set; }

        public override object? Value { get; set; }

        public override void ResetDbType() => DbType = System.Data.DbType.String;
    }

    private sealed class FakeParameterCollection : System.Data.Common.DbParameterCollection
    {
        private readonly List<object> _items = [];

        public override int Count => _items.Count;

        public override object SyncRoot => _items;

        public override int Add(object value)
        {
            _items.Add(value);
            return _items.Count - 1;
        }

        public override void AddRange(Array values)
        {
            foreach (var v in values)
            {
                _items.Add(v!);
            }
        }

        public override void Clear() => _items.Clear();

        public override bool Contains(object value) => _items.Contains(value);

        public override bool Contains(string value) => IndexOf(value) >= 0;

        public override void CopyTo(
            Array array,
            int index) => ((System.Collections.ICollection)_items).CopyTo(array, index);

        public override System.Collections.IEnumerator GetEnumerator() => _items.GetEnumerator();

        public override int IndexOf(object value) => _items.IndexOf(value);

        public override int IndexOf(string parameterName) =>
            _items.FindIndex(p => string.Equals(
                ((System.Data.Common.DbParameter)p).ParameterName,
                parameterName,
                StringComparison.Ordinal));

        public override void Insert(
            int index,
            object value) => _items.Insert(index, value);

        public override void Remove(object value) => _items.Remove(value);

        public override void RemoveAt(int index) => _items.RemoveAt(index);

        public override void RemoveAt(string parameterName)
        {
            var idx = IndexOf(parameterName);
            if (idx >= 0)
            {
                _items.RemoveAt(idx);
            }
        }

        protected override System.Data.Common.DbParameter GetParameter(int index) =>
            (System.Data.Common.DbParameter)_items[index];

        protected override System.Data.Common.DbParameter GetParameter(string parameterName) =>
            GetParameter(IndexOf(parameterName));

        protected override void SetParameter(
            int index,
            System.Data.Common.DbParameter value) => _items[index] = value;

        protected override void SetParameter(
            string parameterName,
            System.Data.Common.DbParameter value) => SetParameter(IndexOf(parameterName), value);
    }

    private sealed class FakeDbException(
        string message,
        int errorCode,
        string? sqlState) : System.Data.Common.DbException(message, errorCode)
    {
        public override string? SqlState { get; } = sqlState;
    }

    [Fact]
    public void AddDapperUploadJobStore_ReplacesInMemoryStoreAndWiresAllIspSlices()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IUploadJobStore, InMemoryUploadJobStore>();
        services.AddSingleton<IUploadJobReader>(sp => sp.GetRequiredService<IUploadJobStore>());

        services.AddDapperUploadJobStore(
            () => new SqliteConnection(_connectionString),
            SqliteDapperUploadJobSqlDialect.Instance,
            opts =>
            {
                opts.JobsTableName = "custom_jobs";
                opts.QuarantineKeysTableName = "custom_qkeys";
            });

        using var provider = services.BuildServiceProvider();
        var store = provider.GetRequiredService<IUploadJobStore>();
        store.Should().BeOfType<DapperUploadJobStore>();
        provider.GetRequiredService<IUploadJobReader>().Should().BeSameAs(store);
        provider.GetRequiredService<IUploadJobWriter>().Should().BeSameAs(store);
        provider.GetRequiredService<IUploadJobQueryStore>().Should().BeSameAs(store);
        provider.GetRequiredService<DapperUploadJobSchemaInitializer>().Should().NotBeNull();
    }

    private async Task<DapperUploadJobStore> CreateInitializedStoreAsync(CancellationToken cancellationToken)
    {
        await using (var setup = new SqliteConnection(_connectionString))
        {
            await setup.OpenAsync(cancellationToken);
            await using var wal = setup.CreateCommand();
            wal.CommandText = "PRAGMA journal_mode=WAL;";
            await wal.ExecuteNonQueryAsync(cancellationToken);
        }

        var factory = new DelegateDapperUploadJobConnectionFactory(() => new SqliteConnection(_connectionString));
        var initializer = new DapperUploadJobSchemaInitializer(factory, SqliteDapperUploadJobSqlDialect.Instance);
        await initializer.EnsureSchemaAsync(cancellationToken);
        return new DapperUploadJobStore(factory, SqliteDapperUploadJobSqlDialect.Instance);
    }

    private static UploadJob CreateSampleJob(
        UploadJobMode mode = UploadJobMode.DeferredWorker,
        UploadJobStatus status = UploadJobStatus.PendingScan,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? expiresAt = null,
        string quarantineReceiptId = "quarantine/item-1",
        string fileKey = "uploads/item-1.pdf",
        int expectedEngineCount = 1,
        UploadPromotionMode promotionMode = UploadPromotionMode.CopyAndDelete)
    {
        var created = createdAt ?? DateTimeOffset.UtcNow;
        var validated = new ValidatedUpload(
            Key: fileKey,
            Original: new IncomingUpload("file", "document.pdf"),
            MimeType: "application/pdf",
            Length: 4096,
            Extension: ".pdf",
            ExtensionMatchesMimeType: true,
            Sha256: "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");

        return new UploadJob
        {
            JobId = Guid.NewGuid(),
            OwnerId = "user-42",
            Mode = mode,
            Status = status,
            PipelineName = "default",
            QuarantineTargetName = "quarantine",
            DestinationTargetName = "default",
            Files = [new UploadJobFile(validated, new StorageReceipt(quarantineReceiptId, "v1"))],
            Fields = [new UploadField("category", "invoice")],
            CreatedAtUtc = created,
            UpdatedAtUtc = created,
            ExpiresAtUtc = expiresAt,
            ExpectedEngineCount = expectedEngineCount,
            PromotionMode = promotionMode,
        };
    }
}
