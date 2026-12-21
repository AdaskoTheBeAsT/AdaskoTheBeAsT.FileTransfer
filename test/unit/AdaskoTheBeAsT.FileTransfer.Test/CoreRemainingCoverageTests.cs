using System.Text;
using Moq;

namespace AdaskoTheBeAsT.FileTransfer.Test;

public sealed class CoreRemainingCoverageTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "ft-core-rem-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentStreamViewsCoversGuardsDoubleDisposeDisposedSourceAndLegacyReadAsyncAsync()
    {
        var ct = TestContext.Current.CancellationToken;

        using (var nonSeekable = new NonReadableStream())
        {
            Action create = () => _ = ConcurrentStreamViews.Create(nonSeekable, 1);
            create.Should().ThrowExactly<ArgumentException>();
        }

        using (var pastEnd = new MemoryStream([1, 2, 3]))
        {
            pastEnd.Seek(10, SeekOrigin.Begin);
            Action create = () => _ = ConcurrentStreamViews.Create(pastEnd, 1);
            create.Should().ThrowExactly<ArgumentException>();
        }

        using (var throwSource = new ThrowOnSetPositionStream())
        {
            var views = ConcurrentStreamViews.Create(throwSource, 1);
            throwSource.ThrowOnPositionSet = true;
            views.Dispose();
            views.Dispose();
        }

        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "data.bin");
        await File.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes("hello"), ct);

        using (var fileStream = File.OpenRead(path))
        using (var fileViews = ConcurrentStreamViews.Create(fileStream, 1))
        {
            var buf = new byte[5];
#pragma warning disable CA1835
            var read = await fileViews.Views[0].ReadAsync(buf, 0, 5, ct);
#pragma warning restore CA1835
            read.Should().Be(5);
            Encoding.UTF8.GetString(buf).Should().Be("hello");
        }

        using (var wrapper = new SeekableWrapperStream(Encoding.UTF8.GetBytes("world")))
        using (var syncViews = ConcurrentStreamViews.Create(wrapper, 1))
        {
            var buf = new byte[5];
#pragma warning disable CA1835
            var read = await syncViews.Views[0].ReadAsync(buf, 0, 5, ct);
#pragma warning restore CA1835
            read.Should().Be(5);
            Encoding.UTF8.GetString(buf).Should().Be("world");
        }
    }

    [Fact]
    public async Task UploadStagingCoversBeginFailureReleaseAndLegacyWriteAsyncAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);

        var blockingFile = Path.Combine(_root, "not-a-directory");
        await File.WriteAllTextAsync(blockingFile, "block", ct);
        var blockedStaging = new UploadStaging(
            new UploadStagingOptions
            {
                Directory = blockingFile,
                ByteBudget = 64 * 1024 * 1024,
            });
        Action beginBlocked = () => _ = blockedStaging.Begin(
            new UploadLimits
            {
                MaxFileBytes = 512,
                MaxBatchBytes = 512,
            });
        beginBlocked.Should().Throw<IOException>();

        var stagingDir = Path.Combine(_root, "staging");
        Directory.CreateDirectory(stagingDir);
        var nonGuidWorkspaceDir = Path.Combine(stagingDir, "upload-not-a-guid");
        Directory.CreateDirectory(nonGuidWorkspaceDir);
        Directory.SetLastWriteTimeUtc(nonGuidWorkspaceDir, DateTime.UtcNow.AddHours(-5));

        var staging = new UploadStaging(new UploadStagingOptions { Directory = stagingDir });
        staging.RemoveAbandonedWorkspaces(TimeSpan.FromHours(1)).Should().Be(0);
        Directory.Exists(nonGuidWorkspaceDir).Should().BeTrue();

        var workspace = staging.Begin(new UploadLimits());
        try
        {
            var (_, writer) = workspace.CreateFile(new IncomingUpload("file", "note.txt"));
            await using (writer)
            {
                var payload = Encoding.UTF8.GetBytes("legacy-write");
#pragma warning disable CA1835
                await writer.WriteAsync(payload, 0, payload.Length, ct);
#pragma warning restore CA1835
            }

            workspace.Files.Should().ContainSingle().Which.Writer.Length.Should().Be(12);
        }
        finally
        {
            await workspace.CleanAsync();
        }
    }

    [Fact]
    public async Task CompositeUploadStorageCoversNonQuorumUpperBoundSingleErrorRethrowAndCompleteTargetProgressAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var okStorage = new MinimalUploadStorage(new StorageReceipt("ok-1"));

        Action overMax = () => _ = new CompositeUploadStorage(
            [new UploadStorageTarget("t1", okStorage)],
            new CompositeUploadStorageOptions
            {
                WritePolicy = UploadStorageWritePolicy.AllMustSucceed,
                MinimumSucceededTargets = 5,
            });
        overMax.Should().ThrowExactly<ArgumentOutOfRangeException>();

        var failing = new Mock<IUploadStorage>(MockBehavior.Strict);
        failing
            .Setup(s => s.StoreAsync(It.IsAny<ValidatedUpload>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("single-failure"));

        var compositeFail = new CompositeUploadStorage(
        [
            new UploadStorageTarget("ok", okStorage),
            new UploadStorageTarget("bad", failing.Object),
        ],
        new CompositeUploadStorageOptions
        {
            ExecutionMode = UploadExecutionMode.Parallel,
            WritePolicy = UploadStorageWritePolicy.AllMustSucceed,
        });
        var upload = new ValidatedUpload(Guid.NewGuid().ToString("N"), new IncomingUpload("file", "a.txt"), "text/plain", 4);
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("abcd")))
        {
            Func<Task> store = () => compositeFail.StoreAsync(upload, ms, ct);
            await store.Should().ThrowExactlyAsync<IOException>().WithMessage("single-failure");
        }

        var validNonQuorumMin = new CompositeUploadStorage(
            [new UploadStorageTarget("t1", okStorage)],
            new CompositeUploadStorageOptions
            {
                WritePolicy = UploadStorageWritePolicy.AllMustSucceed,
                MinimumSucceededTargets = 1,
            });
        validNonQuorumMin.Should().NotBeNull();

        var reported = new List<long>();
        var compositeOk = new CompositeUploadStorage([new UploadStorageTarget("minimal", okStorage)]);
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("abcd")))
        {
            await compositeOk.StoreAsync(
                upload,
                ms,
                new Progress<long>(v => reported.Add(v)),
                targetProgress: null,
                ct);
        }

        reported.Should().NotBeNull();
    }

    [Fact]
    public async Task UploadPipelineCoversStagingPropertyCleanupFailureStageAndReportTargetGuardsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var staging = new UploadStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "stage") });
        var detector = new StubNamedMimeDetector(
            "stub",
            (_, _, _) => ValueTask.FromResult(new UploadMimeDetectionResult("text/plain", ".txt", true)));
        var mimePolicy = new UploadMimePolicy(
            detector,
            new UploadMimePolicyOptions { AllowedMimeTypes = ["text/plain"] });
        var scanner = new StubNamedDetailedScanner(
            "clean",
            (_, len, _) => Task.FromResult(new UploadScanResult(ScanVerdict.Clean, "clean", len)));
        var pipeline = new UploadPipeline(staging, mimePolicy, scanner);

        pipeline.Staging.Should().BeSameAs(staging);

        using (var probe = new MemoryStream(Encoding.UTF8.GetBytes("hello")))
        {
            var detected = await mimePolicy.DetectAndRequireAllowedAsync(probe, "hello.txt", ct);
            detected.MimeType.Should().Be("text/plain");
        }

        var captureStorage = new TargetProgressCaptureStorage();
        var plainProgress = new Mock<IUploadProgress>(MockBehavior.Strict);
        plainProgress
            .Setup(p => p.ReportAsync(It.IsAny<UploadProgress>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask);
        await pipeline.RunAsync(
            async (ws, token) =>
            {
                var (_, writer) = ws.CreateFile(new IncomingUpload("f", "a.txt"));
                await using (writer)
                {
                    await writer.WriteAsync(Encoding.UTF8.GetBytes("abc"), token);
                }

                return [];
            },
            captureStorage,
            new UploadLimits(),
            plainProgress.Object,
            ct);

        var fullProgress = new RecordingComponentProgress();
        var captureStorage2 = new TargetProgressCaptureStorage();
        await pipeline.RunAsync(
            async (ws, token) =>
            {
                var (_, writer) = ws.CreateFile(new IncomingUpload("f", "b.txt"));
                await using (writer)
                {
                    await writer.WriteAsync(Encoding.UTF8.GetBytes("abc"), token);
                }

                return [];
            },
            captureStorage2,
            new UploadLimits(),
            fullProgress,
            ct);
        captureStorage2.CapturedProgress.Should().NotBeNull();
        captureStorage2.CapturedProgress.ReportTarget(
            new StorageTargetProgressUpdate("t1", UploadStorageTargetStatus.Completed, 3, 3, 3));

        var calls = 0;
        var failingRollbackStorage = new Mock<IUploadStorage>(MockBehavior.Strict);
        failingRollbackStorage
            .Setup(s => s.StoreAsync(It.IsAny<ValidatedUpload>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns((ValidatedUpload file, Stream _, CancellationToken _) =>
            {
                calls++;
                if (calls == 1)
                {
                    return Task.FromResult(new StorageReceipt(file.Key));
                }

                return Task.FromException<StorageReceipt>(new IOException("second-store-failed"));
            });
        failingRollbackStorage
            .Setup(s => s.DeleteAsync(It.IsAny<StorageReceipt>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("rollback-delete-failed"));

        Func<Task> failingRun = () => pipeline.RunAsync(
            async (ws, token) =>
            {
                var (_, w1) = ws.CreateFile(new IncomingUpload("f", "1.txt"));
                await using (w1)
                {
                    await w1.WriteAsync(Encoding.UTF8.GetBytes("one"), token);
                }

                var (_, w2) = ws.CreateFile(new IncomingUpload("f", "2.txt"));
                await using (w2)
                {
                    await w2.WriteAsync(Encoding.UTF8.GetBytes("two"), token);
                }

                return [];
            },
            failingRollbackStorage.Object,
            new UploadLimits(),
            progress: null,
            ct);

        await failingRun.Should().ThrowAsync<AggregateException>();
    }

    [Fact]
    public async Task InMemoryUploadJobStorePromotionServiceMimeDetectorDirectoryStorageAndDownloadRangeEdgeCasesAsync()
    {
        var ct = TestContext.Current.CancellationToken;

        new DownloadRange(0, 9).Length.Should().Be(10);
        new DownloadRange(5).Length.Should().BeNull();

        var dirStorage = new DirectoryUploadStorage(Path.Combine(_root, "dir-storage"));
        Func<Task> badDelete = () => dirStorage.DeleteAsync(new StorageReceipt("not-a-guid"), ct);
        await badDelete.Should().ThrowExactlyAsync<ArgumentException>();

        var jobStore = new InMemoryUploadJobStore();
        var now = DateTimeOffset.UtcNow;
        var sampleJob = new UploadJob
        {
            JobId = Guid.NewGuid(),
            OwnerId = "u1",
            Mode = UploadJobMode.CloudAsync,
            Status = UploadJobStatus.PendingScan,
            PipelineName = "pipe",
            QuarantineTargetName = "quarantine",
            DestinationTargetName = "target",
            Files = [],
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(-5),
        };
        (await jobStore.TryTransitionAsync(Guid.NewGuid(), UploadJobStatus.PendingScan, sampleJob, ct)).Should().BeFalse();
        (await jobStore.TryUpdateAsync(Guid.NewGuid(), j => j, ct)).Should().BeNull();

        var job2 = sampleJob with { JobId = Guid.NewGuid() };
        var terminalJob = sampleJob with
        {
            JobId = Guid.NewGuid(),
            Status = UploadJobStatus.Completed,
            Files =
            [
                new UploadJobFile(
                    new ValidatedUpload(Guid.NewGuid().ToString("N"), new IncomingUpload("f", "done.txt"), "text/plain", 4),
                    new StorageReceipt("done-key"),
                    Verdict: ScanVerdict.Clean),
            ],
        };
        await jobStore.CreateAsync(sampleJob, ct);
        await jobStore.CreateAsync(job2, ct);
        await jobStore.CreateAsync(terminalJob, ct);
        (await jobStore.ListByStatusAsync(UploadJobStatus.PendingScan, limit: 1, ct)).Should().ContainSingle();
        (await jobStore.ListExpiredAsync(now, limit: 1, ct)).Should().ContainSingle();
        (await jobStore.FindByQuarantineObjectKeyAsync("done-key", ct)).Should().BeNull();

        var neverStrategy = new Mock<IUploadPromotionStrategy>(MockBehavior.Strict);
        neverStrategy.SetupGet(s => s.Priority).Returns(1);
        neverStrategy.Setup(s => s.CanPromote(It.IsAny<UploadPromotionContext>())).Returns(false);
        var promotionService = new DefaultUploadPromotionService([neverStrategy.Object]);
        var fileJob = sampleJob with
        {
            Status = UploadJobStatus.Promoting,
            Files =
            [
                new UploadJobFile(
                    new ValidatedUpload(Guid.NewGuid().ToString("N"), new IncomingUpload("f", "doc.txt"), "text/plain", 4),
                    new StorageReceipt("q-key"),
                    Verdict: ScanVerdict.Clean),
            ],
        };
        var quarantine = new MinimalUploadStorage(new StorageReceipt("q-key"));
        var target = new MinimalUploadStorage(new StorageReceipt("t-key"));
        Func<Task> promote = () => promotionService.PromoteBatchAsync(fileJob, quarantine, null, target, cancellationToken: ct);
        await promote.Should().ThrowExactlyAsync<InvalidOperationException>();

        var customDetector = new Mock<INamedUploadMimeDetector>(MockBehavior.Strict);
        customDetector.SetupGet(d => d.DetectorName).Returns("custom");
        customDetector
            .Setup(d => d.DetectResultAsync(It.IsAny<Stream>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((Stream _, string? _, CancellationToken _) =>
                ValueTask.FromResult(new UploadMimeDetectionResult("application/x-custom-foo", ".foo", ExtensionMatchesMimeType: true)));
        var compositeDetector = new CompositeUploadMimeDetector(
            [customDetector.Object, customDetector.Object],
            new CompositeUploadMimeDetectorOptions { Strategy = UploadMimeDetectionStrategy.Unanimous });
        using var sampleStream = new MemoryStream(Encoding.UTF8.GetBytes("data"));
        var normalized = await compositeDetector.DetectResultAsync(sampleStream, "file.bar", ct);
        normalized.MimeType.Should().Be("application/x-custom-foo");
        normalized.ExtensionMatchesMimeType.Should().BeTrue();

        var firstDetectedComposite = new CompositeUploadMimeDetector(
            [customDetector.Object, customDetector.Object],
            new CompositeUploadMimeDetectorOptions { Strategy = UploadMimeDetectionStrategy.FirstDetected });
        sampleStream.Position = 0;
        var firstNormalized = await firstDetectedComposite.DetectResultAsync(sampleStream, "file.bar", ct);
        firstNormalized.MimeType.Should().Be("application/x-custom-foo");
        firstNormalized.ExtensionMatchesMimeType.Should().BeTrue();

        var fallbackDownload = new Mock<IDownloadStorage>(MockBehavior.Strict);
        fallbackDownload
            .Setup(s => s.OpenReadAsync(It.Is<DownloadRequest>(r => r.Id == "fallback-id"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new DownloadResult(new MemoryStream(Encoding.UTF8.GetBytes("ok"), writable: false), 2, "text/plain"));
        var compositeDownload = new CompositeDownloadStorage([new DownloadStorageTarget("primary", fallbackDownload.Object)]);
        var unmatchedReceiptRequest = new DownloadRequest("fallback-id")
        {
            Targets =
            [
                new StorageTargetReceipt("other-target", Succeeded: true, Receipt: new StorageReceipt("other-id")),
            ],
        };
        await using var downloadResult = await compositeDownload.OpenReadAsync(unmatchedReceiptRequest, ct);
        downloadResult.TargetName.Should().Be("primary");
    }
}
