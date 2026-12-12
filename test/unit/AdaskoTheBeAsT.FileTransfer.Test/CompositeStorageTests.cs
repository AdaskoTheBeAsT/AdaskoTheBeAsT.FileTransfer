using System.Collections.Concurrent;
using System.Text;

namespace AdaskoTheBeAsT.FileTransfer.Test;

public sealed class CompositeStorageTests
{
    private static readonly byte[] SamplePdf =
        "%PDF-1.7\nComposite multi-storage payload for verification.\n"u8.ToArray();

    [Fact]
    public async Task CompositeUploadStorage_ParallelAllMustSucceed_WritesConcurrentlyAndPreservesPerTargetReceipts()
    {
        var token = TestContext.Current.CancellationToken;
        using var bothEntered = new CountdownEvent(2);
        var storeA = new FakeUploadStorage(
            "id-a",
            "etag-a",
            onStore: async (
                data,
                progress,
                ct) =>
            {
                bothEntered.Signal();
                bothEntered.Wait(TimeSpan.FromSeconds(5), ct).Should().BeTrue("both targets should run concurrently");
                progress?.Report(data.Length / 2);
                await Task.Delay(15, ct);
                progress?.Report(data.Length);
            });
        var storeB = new FakeUploadStorage(
            "id-b",
            "etag-b",
            onStore: async (
                data,
                progress,
                ct) =>
            {
                bothEntered.Signal();
                bothEntered.Wait(TimeSpan.FromSeconds(5), ct).Should().BeTrue("both targets should run concurrently");
                progress?.Report(data.Length / 2);
                await Task.Delay(15, ct);
                progress?.Report(data.Length);
            });

        var composite = new CompositeUploadStorage(
            [
                new UploadStorageTarget("s3", storeA, IsPrimary: true),
                new UploadStorageTarget("gdrive", storeB),
            ],
            new CompositeUploadStorageOptions
            {
                ExecutionMode = UploadExecutionMode.Parallel,
                WritePolicy = UploadStorageWritePolicy.AllMustSucceed,
            });

        var file = CreateValidatedUpload(SamplePdf.Length);
        using var stream = new MemoryStream(SamplePdf, writable: false);
        var receipt = await composite.StoreAsync(file, stream, token);

        receipt.Id.Should().Be("id-a");
        receipt.Version.Should().Be("etag-a");
        receipt.Targets.Should().HaveCount(2);
        receipt.GetTargetReceipt("s3").Should().Be(new StorageReceipt("id-a", "etag-a"));
        receipt.GetTargetReceipt("gdrive").Should().Be(new StorageReceipt("id-b", "etag-b"));
        storeA.StoredPayloads["id-a"].Should().Equal(SamplePdf);
        storeB.StoredPayloads["id-b"].Should().Equal(SamplePdf);

        // DeleteAsync uses each target's native receipt ID and version.
        await composite.DeleteAsync(receipt, token);
        storeA.DeletedReceipts.Should().ContainSingle().Which.Should().Be(new StorageReceipt("id-a", "etag-a"));
        storeB.DeletedReceipts.Should().ContainSingle().Which.Should().Be(new StorageReceipt("id-b", "etag-b"));
    }

    [Fact]
    public async Task CompositeUploadStorage_AllMustSucceed_RollsBackConfirmedTargetsWhenOneFails()
    {
        var token = TestContext.Current.CancellationToken;
        var storeA = new FakeUploadStorage("id-a", "v1");
        var storeB = new FakeUploadStorage("id-b", "v2", failWith: new IOException("Store B down"));

        var composite = new CompositeUploadStorage(
            [
                new UploadStorageTarget("a", storeA),
                new UploadStorageTarget("b", storeB),
            ],
            new CompositeUploadStorageOptions
            {
                ExecutionMode = UploadExecutionMode.Sequential,
                WritePolicy = UploadStorageWritePolicy.AllMustSucceed,
            });

        var file = CreateValidatedUpload(SamplePdf.Length);
        using var stream = new MemoryStream(SamplePdf, writable: false);
        var act = () => composite.StoreAsync(file, stream, token);

        (await act.Should().ThrowAsync<IOException>()).WithMessage("Store B down");
        storeA.DeletedReceipts.Should().ContainSingle().Which.Should().Be(new StorageReceipt("id-a", "v1"));
        storeB.DeletedReceipts.Should().BeEmpty();
    }

    [Fact]
    public async Task CompositeUploadStorage_PrimaryRequired_SucceedsWhenSecondaryFailsAndRollsBackWhenPrimaryFails()
    {
        var token = TestContext.Current.CancellationToken;
        var failures = new ConcurrentBag<StorageTargetFailure>();
        var primaryOk = new FakeUploadStorage("primary-id", "pv1");
        var secondaryFail = new FakeUploadStorage("sec-id", "sv1", failWith: new IOException("Mirror offline"));

        var compositeOk = new CompositeUploadStorage(
            [
                new UploadStorageTarget("mirror", secondaryFail),
                new UploadStorageTarget("primary", primaryOk, IsPrimary: true),
            ],
            new CompositeUploadStorageOptions
            {
                ExecutionMode = UploadExecutionMode.Parallel,
                WritePolicy = UploadStorageWritePolicy.PrimaryRequired,
                OnTargetFailure = failures.Add,
            });

        var file = CreateValidatedUpload(SamplePdf.Length);
        using (var stream = new MemoryStream(SamplePdf, writable: false))
        {
            var receipt = await compositeOk.StoreAsync(file, stream, token);
            receipt.Id.Should().Be("primary-id");
            receipt.Version.Should().Be("pv1");
            receipt.Targets.Should().HaveCount(2);
            receipt.Targets![0].TargetName.Should().Be("mirror");
            receipt.Targets[0].Succeeded.Should().BeFalse();
            receipt.Targets[0].Error.Should().Contain("Mirror offline");
            receipt.Targets[1].TargetName.Should().Be("primary");
            receipt.Targets[1].Succeeded.Should().BeTrue();
            receipt.GetTargetReceipt("mirror").Should().BeNull();
            receipt.GetTargetReceipt("primary").Should().Be(new StorageReceipt("primary-id", "pv1"));
        }

        failures.Should().ContainSingle().Which.TargetName.Should().Be("mirror");

        // When primary fails, any secondary that succeeded before cancellation must be rolled back.
        var secondaryOk = new FakeUploadStorage("sec-ok-id", "sv2");
        var primaryFail = new FakeUploadStorage(
            "prim-id",
            "pv2",
            onStore: async (
                _,
                _,
                ct) =>
            {
                await Task.Delay(30, ct);
                throw new IOException("Primary unavailable");
            });

        var compositeFail = new CompositeUploadStorage(
            [
                new UploadStorageTarget("primary", primaryFail, IsPrimary: true),
                new UploadStorageTarget("mirror", secondaryOk),
            ],
            new CompositeUploadStorageOptions
            {
                ExecutionMode = UploadExecutionMode.Parallel,
                WritePolicy = UploadStorageWritePolicy.PrimaryRequired,
            });

        using (var stream = new MemoryStream(SamplePdf, writable: false))
        {
            var act = () => compositeFail.StoreAsync(file, stream, token);
            (await act.Should().ThrowAsync<IOException>()).WithMessage("Primary unavailable");
        }

        secondaryOk.DeletedReceipts.Should().ContainSingle().Which.Id.Should().Be("sec-ok-id");
    }

    [Fact]
    public async Task CompositeUploadStorage_Quorum_EnforcesThresholdAndRollsBackBelowQuorum()
    {
        var token = TestContext.Current.CancellationToken;
        var a = new FakeUploadStorage("a-id", "va", failWith: new IOException("A down"));
        var b = new FakeUploadStorage("b-id", "vb");
        var c = new FakeUploadStorage("c-id", "vc");

        // Default Quorum for 3 targets is majority = 2.
        var compositePass = new CompositeUploadStorage(
            [
                new UploadStorageTarget("a", a, IsPrimary: true),
                new UploadStorageTarget("b", b),
                new UploadStorageTarget("c", c),
            ],
            new CompositeUploadStorageOptions
            {
                ExecutionMode = UploadExecutionMode.Parallel,
                WritePolicy = UploadStorageWritePolicy.Quorum,
            });

        compositePass.RequiredSuccessCount.Should().Be(2);

        var file = CreateValidatedUpload(SamplePdf.Length);
        using (var stream = new MemoryStream(SamplePdf, writable: false))
        {
            var receipt = await compositePass.StoreAsync(file, stream, token);
            // Primary failed, so first succeeded target becomes representative receipt.
            receipt.Id.Should().Be("b-id");
            receipt.Version.Should().Be("vb");
            receipt.Targets.Should().HaveCount(3);
            receipt.Targets!.Count(t => t.Succeeded).Should().Be(2);
            receipt.GetTargetReceipt("a").Should().BeNull();
            receipt.GetTargetReceipt("b").Should().Be(new StorageReceipt("b-id", "vb"));
            receipt.GetTargetReceipt("c").Should().Be(new StorageReceipt("c-id", "vc"));
        }

        // Only 1 of 3 succeeds -> Quorum (2) not met -> roll back the single confirmed target.
        var onlyOneOk = new FakeUploadStorage("ok-id", "vok");
        var fail1 = new FakeUploadStorage("f1", "v1", failWith: new IOException("F1"));
        var fail2 = new FakeUploadStorage("f2", "v2", failWith: new IOException("F2"));
        var compositeFail = new CompositeUploadStorage(
            [
                new UploadStorageTarget("ok", onlyOneOk),
                new UploadStorageTarget("f1", fail1),
                new UploadStorageTarget("f2", fail2),
            ],
            new CompositeUploadStorageOptions
            {
                ExecutionMode = UploadExecutionMode.Sequential,
                WritePolicy = UploadStorageWritePolicy.Quorum,
                MinimumSucceededTargets = 2,
            });

        using (var stream = new MemoryStream(SamplePdf, writable: false))
        {
            var act = () => compositeFail.StoreAsync(file, stream, token);
            await act.Should().ThrowAsync<AggregateException>();
        }

        onlyOneOk.DeletedReceipts.Should().ContainSingle().Which.Id.Should().Be("ok-id");
    }

    [Fact]
    public async Task CompositeUploadStorage_ReportsPerStoreAndAggregatedAverageProgress()
    {
        var token = TestContext.Current.CancellationToken;
        var payload = new byte[1000];
        Array.Fill(payload, (byte)'A');

        var store1 = new FakeUploadStorage(
            "s1",
            "v1",
            onStore: (
                _,
                progress,
                _) =>
            {
                progress?.Report(200);
                progress?.Report(600);
                progress?.Report(1000);
                return Task.CompletedTask;
            });
        var store2 = new FakeUploadStorage(
            "s2",
            "v2",
            onStore: (
                _,
                progress,
                _) =>
            {
                progress?.Report(400);
                progress?.Report(800);
                progress?.Report(1000);
                return Task.CompletedTask;
            });

        var composite = new CompositeUploadStorage(
            [
                new UploadStorageTarget("store-1", store1),
                new UploadStorageTarget("store-2", store2),
            ],
            new CompositeUploadStorageOptions
            {
                ExecutionMode = UploadExecutionMode.Sequential,
                WritePolicy = UploadStorageWritePolicy.AllMustSucceed,
            });

        var aggregatedValues = new List<long>();
        var targetUpdates = new List<StorageTargetProgressUpdate>();

        var receipt = await composite.StoreAsync(
            CreateValidatedUpload(payload.Length),
            new MemoryStream(payload, writable: false),
            new SyncProgress<long>(aggregatedValues.Add),
            new SyncProgress<StorageTargetProgressUpdate>(targetUpdates.Add),
            token);

        receipt.Targets.Should().HaveCount(2);

        // Sequential average across 2 stores of 1000 bytes:
        // store-1: 200->avg 100, 600->avg 300, 1000->avg 500
        // store-2: 400->avg 700, 800->avg 900, 1000->avg 1000
        aggregatedValues.Should().Equal(100L, 300L, 500L, 700L, 900L, 1000L);

        targetUpdates.Should().Contain(u =>
            u.TargetName == "store-1" && u.Status == UploadStorageTargetStatus.InProgress && u.Bytes == 0 &&
            u.AggregatedAverageBytes == 0);
        targetUpdates.Should().Contain(u =>
            u.TargetName == "store-1" && u.Status == UploadStorageTargetStatus.InProgress && u.Bytes == 600 &&
            u.Percentage == 60 && u.AggregatedAverageBytes == 300 && u.AggregatedAveragePercentage == 30);
        targetUpdates.Should().Contain(u =>
            u.TargetName == "store-1" && u.Status == UploadStorageTargetStatus.Completed && u.Bytes == 1000 &&
            u.AggregatedAverageBytes == 500);
        targetUpdates.Should().Contain(u =>
            u.TargetName == "store-2" && u.Status == UploadStorageTargetStatus.InProgress && u.Bytes == 400 &&
            u.AggregatedAverageBytes == 700);
        targetUpdates.Should().Contain(u =>
            u.TargetName == "store-2" && u.Status == UploadStorageTargetStatus.Completed && u.Bytes == 1000 &&
            u.AggregatedAverageBytes == 1000 && u.AggregatedAveragePercentage == 100);
    }

    [Fact]
    public async Task UploadPipeline_WithCompositeUploadStorage_ForwardsPerStoreAndAggregatedAverageProgress()
    {
        var token = TestContext.Current.CancellationToken;
        var stagingDir = Path.Combine(Path.GetTempPath(), "ft-comp-stage-" + Guid.NewGuid().ToString("N"));
        var dirA = Path.Combine(Path.GetTempPath(), "ft-comp-a-" + Guid.NewGuid().ToString("N"));
        var dirB = Path.Combine(Path.GetTempPath(), "ft-comp-b-" + Guid.NewGuid().ToString("N"));
        try
        {
            var payload = new byte[256 * 1024];
            "%PDF-1.7\n"u8.CopyTo(payload);

            var pipeline = new UploadPipeline(
                new UploadStaging(
                    new UploadStagingOptions
                    {
                        Directory = stagingDir,
                        ByteBudget = 128 * 1024 * 1024,
                        MaxConcurrent = 2
                    }),
                new UploadMimePolicy(
                    new ConstantMimeDetector("application/pdf"),
                    new UploadMimePolicyOptions { AllowedMimeTypes = ["application/pdf"] }),
                new CleanScanner());

            var composite = new CompositeUploadStorage(
                [
                    new UploadStorageTarget("disk-a", new DirectoryUploadStorage(dirA), IsPrimary: true),
                    new UploadStorageTarget("disk-b", new DirectoryUploadStorage(dirB)),
                ],
                new CompositeUploadStorageOptions
                {
                    ExecutionMode = UploadExecutionMode.Parallel,
                    WritePolicy = UploadStorageWritePolicy.AllMustSucceed,
                });

            var recorder = new RecordingStorageProgress();
            var result = await pipeline.RunAsync(
                async (
                    workspace,
                    ct) =>
                {
                    var (_, writer) = workspace.CreateFile(new IncomingUpload("file", "report.pdf"));
                    await using (writer)
                    {
                        await writer.WriteAsync(payload, ct);
                    }

                    return [];
                },
                composite,
                UploadLimits.Buffered,
                recorder,
                token);

            result.Files.Should().ContainSingle();
            var receipt = result.Files[0].Storage;
            receipt.Targets.Should().HaveCount(2);
            File.ReadAllBytes(Path.Combine(dirA, receipt.Id)).Should().Equal(payload);
            File.ReadAllBytes(Path.Combine(dirB, receipt.Id)).Should().Equal(payload);

            recorder.TargetEvents.Should().Contain(e =>
                e.FileNumber == 1 && e.TargetName == "disk-a" && e.Status == UploadStorageTargetStatus.InProgress &&
                e.Bytes == 0);
            recorder.TargetEvents.Should().Contain(e =>
                e.FileNumber == 1 && e.TargetName == "disk-a" && e.Status == UploadStorageTargetStatus.Completed &&
                e.Bytes == payload.Length);
            recorder.TargetEvents.Should().Contain(e =>
                e.FileNumber == 1 && e.TargetName == "disk-b" && e.Status == UploadStorageTargetStatus.InProgress &&
                e.Bytes == 0);
            recorder.TargetEvents.Should().Contain(e =>
                e.FileNumber == 1 && e.TargetName == "disk-b" && e.Status == UploadStorageTargetStatus.Completed &&
                e.Bytes == payload.Length);
            recorder.FileEvents.Should().Contain(e =>
                e.FileNumber == 1 && e.Stage == UploadStage.Storing && e.Status == UploadFileStageStatus.Completed &&
                e.Bytes == payload.Length);
        }
        finally
        {
            if (Directory.Exists(stagingDir))
                Directory.Delete(stagingDir, recursive: true);
            if (Directory.Exists(dirA))
                Directory.Delete(dirA, recursive: true);
            if (Directory.Exists(dirB))
                Directory.Delete(dirB, recursive: true);
        }
    }

    [Fact]
    public async Task CompositeDownloadStorage_FailsOverUsingPerTargetReceiptsAndSkipsFailedReplica()
    {
        var token = TestContext.Current.CancellationToken;
        var failovers = new List<DownloadTargetFailover>();
        var observedRequests = new List<(string Target, DownloadRequest Request)>();

        var primaryDown = new FakeDownloadStorage(req =>
        {
            observedRequests.Add(("s3", req));
            throw new DownloadFailedException(DownloadError.Unavailable, "S3 outage");
        });
        var failedOnUpload = new FakeDownloadStorage(req =>
        {
            observedRequests.Add(("skipped-mirror", req));
            throw new InvalidOperationException("Should not be called because upload failed on this target");
        });
        var gdriveOk = new FakeDownloadStorage(req =>
        {
            observedRequests.Add(("gdrive", req));
            req.Id.Should().Be("gdrive-opaque-999");
            req.IfMatch.Should().Be("rev-42");
            return new DownloadResult(
                new MemoryStream(SamplePdf, writable: false),
                SamplePdf.Length,
                "application/pdf",
                "rev-42");
        });

        var download = new CompositeDownloadStorage(
            [
                new DownloadStorageTarget("s3", primaryDown),
                new DownloadStorageTarget("skipped-mirror", failedOnUpload),
                new DownloadStorageTarget("gdrive", gdriveOk),
            ],
            new CompositeDownloadStorageOptions
            {
                OnFailover = failovers.Add,
            });

        var compositeReceipt = new StorageReceipt("s3-key-123", "\"s3-etag\"")
        {
            Targets =
            [
                new StorageTargetReceipt(
                    "s3",
                    Succeeded: true,
                    Receipt: new StorageReceipt("s3-key-123", "\"s3-etag\"")),
                new StorageTargetReceipt("skipped-mirror", Succeeded: false, Error: "Mirror offline"),
                new StorageTargetReceipt(
                    "gdrive",
                    Succeeded: true,
                    Receipt: new StorageReceipt("gdrive-opaque-999", "rev-42")),
            ],
        };

        await using var result = await download.OpenReadAsync(
            compositeReceipt,
            matchVersion: true,
            cancellationToken: token);
        result.TargetName.Should().Be("gdrive");
        result.Version.Should().Be("rev-42");

        using var ms = new MemoryStream();
        await result.Content.CopyToAsync(ms, token);
        ms.ToArray().Should().Equal(SamplePdf);

        observedRequests.Select(r => r.Target).Should().Equal("s3", "gdrive");
        observedRequests[0].Request.Id.Should().Be("s3-key-123");
        observedRequests[0].Request.IfMatch.Should().Be("\"s3-etag\"");
        failovers.Should().ContainSingle().Which.TargetName.Should().Be("s3");
    }

    [Fact]
    public async Task CompositeDownloadStorage_DoesNotFailOverOnPreconditionFailedAndAggregatesAllNotFound()
    {
        var token = TestContext.Current.CancellationToken;
        var secondCalled = false;
        var download = new CompositeDownloadStorage(
        [
            new DownloadStorageTarget(
                "a",
                new FakeDownloadStorage(_ =>
                    throw new DownloadFailedException(DownloadError.PreconditionFailed, "ETag mismatch"))),
            new DownloadStorageTarget(
                "b",
                new FakeDownloadStorage(_ =>
                {
                    secondCalled = true;
                    return new DownloadResult(new MemoryStream(SamplePdf, writable: false));
                })),
        ]);

        var actPrecond = () => download.OpenReadAsync("file-1", ifMatch: "\"stale\"", cancellationToken: token);
        (await actPrecond.Should().ThrowAsync<DownloadFailedException>())
            .Which.Error.Should().Be(DownloadError.PreconditionFailed);
        secondCalled.Should().BeFalse();

        var allMissing = new CompositeDownloadStorage(
        [
            new DownloadStorageTarget(
                "a",
                new FakeDownloadStorage(_ =>
                    throw new DownloadFailedException(DownloadError.NotFound, "Missing in A"))),
            new DownloadStorageTarget(
                "b",
                new FakeDownloadStorage(_ =>
                    throw new DownloadFailedException(DownloadError.NotFound, "Missing in B"))),
        ]);

        var actMissing = () => allMissing.OpenReadAsync("missing-key", cancellationToken: token);
        var ex = (await actMissing.Should().ThrowAsync<DownloadFailedException>()).Which;
        ex.Error.Should().Be(DownloadError.NotFound);
        ex.InnerException.Should().BeOfType<AggregateException>();
    }

    private static ValidatedUpload CreateValidatedUpload(long length) =>
        new(
            Guid.NewGuid().ToString("N"),
            new IncomingUpload("file", "sample.pdf"),
            "application/pdf",
            length,
            ".pdf",
            true);

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    private sealed class ConstantMimeDetector(string mime) : IUploadMimeDetector
    {
        public ValueTask<string?> DetectAsync(
            Stream source,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<string?>(mime);
    }

    private sealed class CleanScanner : IUploadScanner
    {
        public long MaximumFileBytes => UploadLimits.MaximumFileBytes;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(ScanVerdict.Clean);
    }

    private sealed class RecordingStorageProgress : IUploadFileProgress, IUploadStorageProgress
    {
        public ConcurrentQueue<UploadProgress> StageEvents { get; } = new();
        public ConcurrentQueue<UploadFileProgress> FileEvents { get; } = new();
        public ConcurrentQueue<UploadStorageTargetProgress> TargetEvents { get; } = new();

        public ValueTask ReportAsync(
            UploadProgress progress,
            CancellationToken cancellationToken)
        {
            StageEvents.Enqueue(progress);
            return ValueTask.CompletedTask;
        }

        public ValueTask ReportFileAsync(
            UploadFileProgress progress,
            CancellationToken cancellationToken)
        {
            FileEvents.Enqueue(progress);
            return ValueTask.CompletedTask;
        }

        public ValueTask ReportStorageTargetAsync(
            UploadStorageTargetProgress progress,
            CancellationToken cancellationToken)
        {
            TargetEvents.Enqueue(progress);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeUploadStorage(
        string receiptId,
        string? version = null,
        Exception? failWith = null,
        Func<byte[], IProgress<long>?, CancellationToken, Task>? onStore = null)
        : IUploadStorage
    {
        public ConcurrentDictionary<string, byte[]> StoredPayloads { get; } = new();
        public ConcurrentBag<StorageReceipt> DeletedReceipts { get; } = [];

        public Task<StorageReceipt> StoreAsync(
            ValidatedUpload file,
            Stream source,
            CancellationToken cancellationToken) =>
            StoreCoreAsync(source, null, cancellationToken);

        public Task<StorageReceipt> StoreAsync(
            ValidatedUpload file,
            Stream source,
            IProgress<long> progress,
            CancellationToken cancellationToken) =>
            StoreCoreAsync(source, progress, cancellationToken);

        private async Task<StorageReceipt> StoreCoreAsync(
            Stream source,
            IProgress<long>? progress,
            CancellationToken cancellationToken)
        {
            using var ms = new MemoryStream();
            await source.CopyToAsync(ms, cancellationToken);
            var bytes = ms.ToArray();

            if (onStore is not null)
            {
                await onStore(bytes, progress, cancellationToken);
            }

            if (failWith is not null)
            {
                throw failWith;
            }

            StoredPayloads[receiptId] = bytes;
            return new StorageReceipt(receiptId, version);
        }

        public Task DeleteAsync(
            StorageReceipt receipt,
            CancellationToken cancellationToken)
        {
            DeletedReceipts.Add(receipt);
            StoredPayloads.TryRemove(receipt.Id, out _);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDownloadStorage(Func<DownloadRequest, DownloadResult> handler) : IDownloadStorage
    {
        public Task<DownloadResult> OpenReadAsync(
            DownloadRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(request));
    }
}
