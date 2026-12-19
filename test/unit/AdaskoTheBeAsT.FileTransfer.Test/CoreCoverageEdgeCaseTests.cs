using System.Text;
using AdaskoTheBeAsT.Storage.Abstractions;
using Moq;

namespace AdaskoTheBeAsT.FileTransfer.Test;

public sealed class CoreCoverageEdgeCaseTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "ft-core-coverage-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void CompositeUploadScannerConstructorValidatesInputsAndExposesMetadata()
    {
        Action empty = () => _ = new CompositeUploadScanner([]);
        empty.Should().ThrowExactly<ArgumentException>();

        Action nullEntry = () => _ = new CompositeUploadScanner([null!]);
        nullEntry.Should().ThrowExactly<ArgumentException>();

        var scanner = new StubNamedDetailedScanner(
            "s1",
            (_, len, _) => Task.FromResult(new UploadScanResult(ScanVerdict.Clean, "s1", len)));
        Action badMode = () => _ = new CompositeUploadScanner(
            [scanner],
            new CompositeUploadScannerOptions { ExecutionMode = (UploadExecutionMode)999 });
        badMode.Should().ThrowExactly<ArgumentOutOfRangeException>();

        var composite = new CompositeUploadScanner(
            [scanner],
            new CompositeUploadScannerOptions { ExecutionMode = UploadExecutionMode.Parallel });
        composite.Scanners.Should().ContainSingle().Which.Should().BeSameAs(scanner);
        composite.ExecutionMode.Should().Be(UploadExecutionMode.Parallel);
    }

    [Fact]
    public async Task CompositeUploadScannerParallelCancelOnFirstNonCleanAndCombineOutcomesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var startedSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var incompleteScanner = new StubNamedDetailedScanner(
            "scanner-a",
            async (_, _, token) =>
            {
                await startedSecond.Task.WaitAsync(token);
                return new UploadScanResult(
                    ScanVerdict.Incomplete,
                    "scanner-a",
                    0,
                    Findings: [new UploadScanFinding("scanner-a", "PartialTimeout")],
                    ErrorMessage: "Scan timed out.");
            });
        var slowScanner = new StubNamedDetailedScanner(
            "scanner-b",
            async (_, len, token) =>
            {
                startedSecond.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(10), token);
                return new UploadScanResult(ScanVerdict.Clean, "scanner-b", len);
            });

        var composite = new CompositeUploadScanner(
            [incompleteScanner, slowScanner],
            new CompositeUploadScannerOptions
            {
                ExecutionMode = UploadExecutionMode.Parallel,
                CancelOnFirstNonClean = true,
            });

        var updates = new List<UploadScannerProgressUpdate>();
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("payload"));
        var result = await composite.ScanDetailedAsync(
            stream,
            stream.Length,
            (update, _) =>
            {
                updates.Add(update);
                return ValueTask.CompletedTask;
            },
            ct);

        result.Verdict.Should().Be(ScanVerdict.Incomplete);
        result.ErrorMessage.Should().Be("Scan timed out.");
        result.EffectiveEngines.Should().Contain(e => e.EngineName == "scanner-a" && e.Verdict == ScanVerdict.Incomplete);
        updates.Should().Contain(u => u.ScannerName == "scanner-b" && u.Status == UploadScannerStatus.Skipped);
    }

    [Fact]
    public async Task UploadComponentProgressHelperReportsFailureAndFormatsFindingsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var outcome = new UploadScanEngineOutcome(
            "engine-1",
            ScanVerdict.Infected,
            10,
            Findings:
            [
                new UploadScanFinding(string.Empty, "RuleOnly"),
                new UploadScanFinding("Yara", "RuleWithEngine"),
            ],
            Duration: TimeSpan.FromMilliseconds(5));

        var update = UploadComponentProgressHelper.FromEngineOutcome(outcome);
        update.Detail.Should().Be("RuleOnly, Yara:RuleWithEngine");

        var throwingScanner = new Mock<IUploadScanner>(MockBehavior.Strict);
        throwingScanner.SetupGet(s => s.MaximumFileBytes).Returns(1024);
        throwingScanner
            .Setup(s => s.ScanAsync(It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("engine crashed"));

        var progress = new RecordingComponentProgress();
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("data"));
        Func<Task> withProgress = () => UploadComponentProgressHelper.ScanStreamWithProgressAsync(
            throwingScanner.Object,
            stream,
            stream.Length,
            fileNumber: 1,
            progress,
            ct);
        await withProgress.Should().ThrowExactlyAsync<InvalidOperationException>().WithMessage("engine crashed");

        progress.Scanners.Should().Contain(s =>
            s.Status == UploadScannerStatus.Failed
            && s.Verdict == ScanVerdict.Unavailable
            && s.Error == "engine crashed");

        stream.Position = 0;
        Func<Task> withoutProgress = () => UploadComponentProgressHelper.ScanStreamWithProgressAsync(
            throwingScanner.Object,
            stream,
            stream.Length,
            fileNumber: 1,
            progress: null,
            ct);
        await withoutProgress.Should().ThrowExactlyAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task CompositeUploadMimeDetectorValidatesOptionsAndHandlesEmptyAndExtensionOverridesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        Action empty = () => _ = new CompositeUploadMimeDetector([]);
        empty.Should().ThrowExactly<ArgumentException>();

        Action nullEntry = () => _ = new CompositeUploadMimeDetector([null!]);
        nullEntry.Should().ThrowExactly<ArgumentException>();

        var nullDetector = new StubNamedMimeDetector(
            "d1",
            (_, _, _) => ValueTask.FromResult(new UploadMimeDetectionResult(null)));

        Action badMode = () => _ = new CompositeUploadMimeDetector(
            [nullDetector],
            new CompositeUploadMimeDetectorOptions { ExecutionMode = (UploadExecutionMode)99 });
        badMode.Should().ThrowExactly<ArgumentOutOfRangeException>();

        Action badStrategy = () => _ = new CompositeUploadMimeDetector(
            [nullDetector],
            new CompositeUploadMimeDetectorOptions { Strategy = (UploadMimeDetectionStrategy)99 });
        badStrategy.Should().ThrowExactly<ArgumentOutOfRangeException>();

        var consensusEmpty = new CompositeUploadMimeDetector(
            [nullDetector, nullDetector],
            new CompositeUploadMimeDetectorOptions
            {
                ExecutionMode = UploadExecutionMode.Sequential,
                Strategy = UploadMimeDetectionStrategy.Consensus,
            });
        consensusEmpty.Detectors.Should().HaveCount(2);
        consensusEmpty.ExecutionMode.Should().Be(UploadExecutionMode.Sequential);
        consensusEmpty.Strategy.Should().Be(UploadMimeDetectionStrategy.Consensus);

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("hello"));
        var emptyWithName = await consensusEmpty.DetectResultAsync(stream, "file.bin", ct);
        emptyWithName.MimeType.Should().BeNull();
        emptyWithName.ExtensionMatchesMimeType.Should().BeFalse();

        stream.Position = 0;
        var firstEmpty = new CompositeUploadMimeDetector(
            [nullDetector, nullDetector],
            new CompositeUploadMimeDetectorOptions { Strategy = UploadMimeDetectionStrategy.FirstDetected });
        var emptyNoName = await firstEmpty.DetectResultAsync(stream, fileName: null, ct);
        emptyNoName.MimeType.Should().BeNull();
        emptyNoName.ExtensionMatchesMimeType.Should().BeNull();

        var customMatchDetector = new StubNamedMimeDetector(
            "custom",
            (_, _, _) => ValueTask.FromResult(
                new UploadMimeDetectionResult("application/x-custom-ft", ".cft", ExtensionMatchesMimeType: true)));

        stream.Position = 0;
        var firstOverride = new CompositeUploadMimeDetector(
            [customMatchDetector],
            new CompositeUploadMimeDetectorOptions { Strategy = UploadMimeDetectionStrategy.FirstDetected });
        var overrideResult = await firstOverride.DetectResultAsync(stream, "doc.alt", ct);
        overrideResult.ExtensionMatchesMimeType.Should().BeTrue();

        stream.Position = 0;
        var consensusOverride = new CompositeUploadMimeDetector(
            [customMatchDetector],
            new CompositeUploadMimeDetectorOptions { Strategy = UploadMimeDetectionStrategy.Consensus });
        var consensusOverrideResult = await consensusOverride.DetectResultAsync(stream, "doc.alt", ct);
        consensusOverrideResult.ExtensionMatchesMimeType.Should().BeTrue();
    }

    [Fact]
    public async Task CompositeUploadProgressNotifierHandlesNullAndThrowingForUserAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var nullTransport = new Mock<IUploadProgressTransport>(MockBehavior.Strict);
        nullTransport.Setup(t => t.ForUser("u1", It.IsAny<Guid>())).Returns((IUploadProgress)null!);

        var singleNotifier = new CompositeUploadProgressNotifier([nullTransport.Object]);
        singleNotifier.ForUser("u1", Guid.NewGuid()).Should().BeSameAs(NullUploadProgress.Instance);

        var throwingTransport = new Mock<IUploadProgressTransport>(MockBehavior.Strict);
        throwingTransport
            .Setup(t => t.ForUser("u1", It.IsAny<Guid>()))
            .Throws(new InvalidOperationException("sink creation failed"));

        var healthySink = new RecordingComponentProgress();
        var healthyTransport = new Mock<IUploadProgressTransport>(MockBehavior.Strict);
        healthyTransport.Setup(t => t.ForUser("u1", It.IsAny<Guid>())).Returns(healthySink);

        var multiNotifier = new CompositeUploadProgressNotifier([throwingTransport.Object, healthyTransport.Object]);
        var resolved = multiNotifier.ForUser("u1", Guid.NewGuid());
        resolved.Should().BeSameAs(healthySink);
        await resolved.ReportAsync(new UploadProgress(UploadStage.Receiving), ct);
        healthySink.Batch.Should().ContainSingle();

        var allThrowing = new CompositeUploadProgressNotifier([throwingTransport.Object, nullTransport.Object]);
        allThrowing.ForUser("u1", Guid.NewGuid()).Should().BeSameAs(NullUploadProgress.Instance);
    }

    [Fact]
    public async Task UploadContractsAndDetailedScanResultEdgeCasesWorkAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var plainReceipt = new StorageReceipt("id-1");
        plainReceipt.GetTargetReceipt("primary").Should().BeNull();

        IUploadStorage minimalStorage = new MinimalUploadStorage(plainReceipt);
        var upload = new ValidatedUpload(Guid.NewGuid().ToString("N"), new IncomingUpload("file", "a.txt"), "text/plain", 4);
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes("test"));
        var receipt = await minimalStorage.StoreAsync(upload, ms, new Progress<long>(), ct);
        receipt.Should().Be(plainReceipt);

        new UploadScanResult(
            ScanVerdict.Infected,
            "s",
            10,
            Findings: [new UploadScanFinding(string.Empty, "BareRule"), new UploadScanFinding("Clam", "Eicar")])
            .FormatSummary()
            .Should()
            .Be("BareRule, Clam:Eicar");

        new UploadScanResult(ScanVerdict.Unavailable, "s", 0, ErrorMessage: "backend down")
            .FormatSummary()
            .Should()
            .Be("backend down");

        new UploadScanResult(
            ScanVerdict.Clean,
            "s",
            10,
            Engines:
            [
                new UploadScanEngineOutcome("ClamAV", ScanVerdict.Clean, 10, RulesOrDatabaseVersion: "27500"),
                new UploadScanEngineOutcome("YaraX", ScanVerdict.Clean, 10),
            ])
            .FormatSummary()
            .Should()
            .Be("ClamAV=Clean (27500); YaraX=Clean");

        new UploadScanResult(ScanVerdict.Clean, "PlainScanner", 10).FormatSummary().Should().Be("PlainScanner=Clean");
        new UploadScanResult(ScanVerdict.Clean, string.Empty, 10).FormatSummary().Should().BeNull();
    }

    [Fact]
    public void UploadMimeExtensionMapCoversBlankUnsafeAndAdditionalExtensionPaths()
    {
        UploadMimeExtensionMap.NormalizeExtension("   ").Should().BeNull();
        UploadMimeExtensionMap.NormalizeExtension(".").Should().BeNull();
        UploadMimeExtensionMap.NormalizeExtension(".bad!ext").Should().BeNull();
        UploadMimeExtensionMap.ExtractExtension("file.bad!ext").Should().BeNull();

        UploadMimeExtensionMap.TryGetCanonicalExtension("   ").Should().BeNull();
        UploadMimeExtensionMap.TryGetCanonicalExtension("application/x-unknown-ft").Should().BeNull();
        UploadMimeExtensionMap.TryGetCanonicalExtension("application/pdf").Should().Be(".pdf");

        UploadMimeExtensionMap.GetKnownExtensions("  ").Should().BeEmpty();
        UploadMimeExtensionMap.GetKnownExtensions("application/x-unknown-ft").Should().BeEmpty();
        UploadMimeExtensionMap.GetKnownExtensions("image/jpeg").Should().Contain(".jpg");

        UploadMimeExtensionMap.IsExtensionMatch(" ", ".pdf").Should().BeFalse();
        UploadMimeExtensionMap.IsExtensionMatch("application/pdf", ".bad!").Should().BeFalse();
        UploadMimeExtensionMap.IsExtensionMatch("application/x-custom", ".cft", ["bad!", "cft"]).Should().BeTrue();

        var blankMimeWithFile = UploadMimeExtensionMap.CreateResult("  ", "a.txt");
        blankMimeWithFile.MimeType.Should().BeNull();
        blankMimeWithFile.ExtensionMatchesMimeType.Should().BeFalse();

        var blankMimeNoFile = UploadMimeExtensionMap.CreateResult(null);
        blankMimeNoFile.ExtensionMatchesMimeType.Should().BeNull();

        var fromAdditional = UploadMimeExtensionMap.CreateResult(
            "application/x-custom-ft",
            "doc.cft",
            preferredExtension: null,
            additionalKnownExtensions: [" ", "bad!", ".CFT"]);
        fromAdditional.Extension.Should().Be(".cft");
        fromAdditional.ExtensionMatchesMimeType.Should().BeTrue();

        var allInvalidAdditional = UploadMimeExtensionMap.CreateResult(
            "application/x-custom-ft",
            "doc.cft",
            preferredExtension: null,
            additionalKnownExtensions: [" ", "bad!"]);
        allInvalidAdditional.Extension.Should().BeNull();
    }

    [Fact]
    public async Task CompositeUploadStorageCoversValidationProgressPoliciesRollbackAndDeleteAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var okStorage = new Mock<IUploadStorage>(MockBehavior.Loose);
        okStorage
            .Setup(s => s.StoreAsync(It.IsAny<ValidatedUpload>(), It.IsAny<Stream>(), It.IsAny<IProgress<long>>(), It.IsAny<CancellationToken>()))
            .Returns((ValidatedUpload _, Stream src, IProgress<long> prog, CancellationToken token) => StoreAndReportAsync(src, prog, token));
        okStorage
            .Setup(s => s.StoreAsync(It.IsAny<ValidatedUpload>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new StorageReceipt("r-plain"));
        okStorage
            .Setup(s => s.DeleteAsync(It.IsAny<StorageReceipt>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        Action empty = () => _ = new CompositeUploadStorage([]);
        empty.Should().ThrowExactly<ArgumentException>();
        Action nullEntry = () => _ = new CompositeUploadStorage([null!]);
        nullEntry.Should().ThrowExactly<ArgumentException>();
        Action dupName = () => _ = new CompositeUploadStorage(
        [
            new UploadStorageTarget("a", okStorage.Object),
            new UploadStorageTarget("a", okStorage.Object),
        ]);
        dupName.Should().ThrowExactly<ArgumentException>();
        Action twoPrimaries = () => _ = new CompositeUploadStorage(
        [
            new UploadStorageTarget("a", okStorage.Object, IsPrimary: true),
            new UploadStorageTarget("b", okStorage.Object, IsPrimary: true),
        ]);
        twoPrimaries.Should().ThrowExactly<ArgumentException>();

        var validTarget = new UploadStorageTarget("a", okStorage.Object, IsPrimary: true);
        Action badExec = () => _ = new CompositeUploadStorage(
            [validTarget],
            new CompositeUploadStorageOptions { ExecutionMode = (UploadExecutionMode)99 });
        badExec.Should().ThrowExactly<ArgumentOutOfRangeException>();
        Action badPolicy = () => _ = new CompositeUploadStorage(
            [validTarget],
            new CompositeUploadStorageOptions { WritePolicy = (UploadStorageWritePolicy)99 });
        badPolicy.Should().ThrowExactly<ArgumentOutOfRangeException>();
        Action badTimeout = () => _ = new CompositeUploadStorage(
            [validTarget],
            new CompositeUploadStorageOptions { RollbackTimeout = TimeSpan.Zero });
        badTimeout.Should().ThrowExactly<ArgumentOutOfRangeException>();
        Action badQuorum = () => _ = new CompositeUploadStorage(
            [validTarget],
            new CompositeUploadStorageOptions { WritePolicy = UploadStorageWritePolicy.Quorum, MinimumSucceededTargets = 5 });
        badQuorum.Should().ThrowExactly<ArgumentOutOfRangeException>();
        Action badNonQuorumMin = () => _ = new CompositeUploadStorage(
            [validTarget],
            new CompositeUploadStorageOptions { WritePolicy = UploadStorageWritePolicy.AllMustSucceed, MinimumSucceededTargets = 0 });
        badNonQuorumMin.Should().ThrowExactly<ArgumentOutOfRangeException>();

        // Sequential PrimaryRequired where primary is second target, secondary fails, OnTargetFailure throws, and dual progress is used.
        var failStorage = new Mock<IUploadStorage>(MockBehavior.Loose);
        failStorage
            .Setup(s => s.StoreAsync(It.IsAny<ValidatedUpload>(), It.IsAny<Stream>(), It.IsAny<IProgress<long>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("secondary disk full"));
        failStorage
            .Setup(s => s.StoreAsync(It.IsAny<ValidatedUpload>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("secondary disk full"));

        var composite = new CompositeUploadStorage(
        [
            new UploadStorageTarget("secondary", failStorage.Object),
            new UploadStorageTarget("primary", okStorage.Object, IsPrimary: true),
        ],
        new CompositeUploadStorageOptions
        {
            ExecutionMode = UploadExecutionMode.Sequential,
            WritePolicy = UploadStorageWritePolicy.PrimaryRequired,
            OnTargetFailure = _ => throw new InvalidOperationException("telemetry callback failed"),
        });

        composite.Targets.Should().HaveCount(2);
        composite.PrimaryTargetName.Should().Be("primary");
        composite.ExecutionMode.Should().Be(UploadExecutionMode.Sequential);

        var upload = new ValidatedUpload(Guid.NewGuid().ToString("N"), new IncomingUpload("file", "a.txt"), "text/plain", 4);
        var aggregated = new List<long>();
        var targetUpdates = new List<StorageTargetProgressUpdate>();
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("abcd")))
        {
            var receipt = await composite.StoreAsync(
                upload,
                ms,
                new Progress<long>(v => aggregated.Add(v)),
                new Progress<StorageTargetProgressUpdate>(u => targetUpdates.Add(u)),
                ct);
            receipt.Targets.Should().HaveCount(2);
            receipt.Targets.Should().Contain(t => t.TargetName == "secondary" && !t.Succeeded && t.Error == "secondary disk full");
        }

        // Cover (null, null) and (agg, null) overloads of StoreAsync(file, source, agg, target, ct).
        var singleComposite = new CompositeUploadStorage([validTarget]);
        using (var ms1 = new MemoryStream(Encoding.UTF8.GetBytes("abcd")))
        {
            await singleComposite.StoreAsync(upload, ms1, null, null, ct);
        }

        using (var ms2 = new MemoryStream(Encoding.UTF8.GetBytes("abcd")))
        {
            await singleComposite.StoreAsync(upload, ms2, new Progress<long>(), null, ct);
        }

        // DeleteAsync with plain receipt (Targets == null) fans out to all targets.
        await singleComposite.DeleteAsync(new StorageReceipt("plain-id"), ct);
        okStorage.Verify(s => s.DeleteAsync(It.Is<StorageReceipt>(r => r.Id == "plain-id"), ct), Times.Once);

        // Parallel PrimaryRequired: primary fails and cancels slow sibling.
        var slowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowStorage = new Mock<IUploadStorage>(MockBehavior.Loose);
        slowStorage
            .Setup(s => s.StoreAsync(It.IsAny<ValidatedUpload>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns((ValidatedUpload _, Stream _, CancellationToken token) => DelayStoreAsync(slowStarted, token));
        var failingPrimary = new Mock<IUploadStorage>(MockBehavior.Loose);
        failingPrimary
            .Setup(s => s.StoreAsync(It.IsAny<ValidatedUpload>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns((ValidatedUpload _, Stream _, CancellationToken token) => WaitAndFailStoreAsync(slowStarted, token));

        var parallelPrimary = new CompositeUploadStorage(
        [
            new UploadStorageTarget("primary", failingPrimary.Object, IsPrimary: true),
            new UploadStorageTarget("slow", slowStorage.Object),
        ],
        new CompositeUploadStorageOptions
        {
            ExecutionMode = UploadExecutionMode.Parallel,
            WritePolicy = UploadStorageWritePolicy.PrimaryRequired,
        });
        using (var ms3 = new MemoryStream(Encoding.UTF8.GetBytes("abcd")))
        {
            Func<Task> act = () => parallelPrimary.StoreAsync(upload, ms3, ct);
            await act.Should().ThrowExactlyAsync<IOException>().WithMessage("primary down");
        }

        // Parallel Quorum: two failures out of 3 (requires 2) triggers cancellation and throws AggregateException.
        var quorumFail = new CompositeUploadStorage(
        [
            new UploadStorageTarget("t1", failStorage.Object),
            new UploadStorageTarget("t2", failStorage.Object),
            new UploadStorageTarget("t3", okStorage.Object),
        ],
        new CompositeUploadStorageOptions
        {
            ExecutionMode = UploadExecutionMode.Parallel,
            WritePolicy = UploadStorageWritePolicy.Quorum,
            MinimumSucceededTargets = 2,
        });
        using (var ms4 = new MemoryStream(Encoding.UTF8.GetBytes("abcd")))
        {
            Func<Task> act = () => quorumFail.StoreAsync(upload, ms4, ct);
            await act.Should().ThrowAsync<AggregateException>();
        }
    }

    [Fact]
    public async Task ConcurrentStreamViewsCoversFileStreamAndSynchronizedSeekableStreamSurfacesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);
        var filePath = Path.Combine(_root, "sample.bin");
        var payload = Encoding.UTF8.GetBytes("0123456789ABCDEF");
        await File.WriteAllBytesAsync(filePath, payload, ct);

        static async Task<UploadScanResult> ExerciseViewStreamAsync(
            Stream view,
            long length,
            CancellationToken token)
        {
            view.CanRead.Should().BeTrue();
            view.CanSeek.Should().BeTrue();
            view.CanWrite.Should().BeFalse();
            view.Length.Should().Be(length);

            var buf = new byte[4];
            ReadSyncPrefix(view, "0123");

            view.Position = 4;
            (await view.ReadAsync(buf, 0, 4, token)).Should().Be(4);
            Encoding.UTF8.GetString(buf).Should().Be("4567");

            view.Seek(2, SeekOrigin.Current).Should().Be(10);
            view.Seek(-2, SeekOrigin.End).Should().Be(length - 2);
            view.Seek(0, SeekOrigin.Begin).Should().Be(0);

            var span = new byte[2];
            view.Read(span.AsSpan()).Should().Be(2);

            view.Position = length;
            view.Read(span.AsSpan()).Should().Be(0);
            (await view.ReadAsync(span.AsMemory(), token)).Should().Be(0);

            Action negSeek = () => view.Seek(-1, SeekOrigin.Begin);
            negSeek.Should().ThrowExactly<IOException>();
            Action badOrigin = () => view.Seek(0, (SeekOrigin)99);
            badOrigin.Should().ThrowExactly<ArgumentOutOfRangeException>();
            Action flush = view.Flush;
            flush.Should().ThrowExactly<NotSupportedException>();
            Action setLen = () => view.SetLength(1);
            setLen.Should().ThrowExactly<NotSupportedException>();
            Action write = () => view.Write(buf, 0, 1);
            write.Should().ThrowExactly<NotSupportedException>();

            return new UploadScanResult(ScanVerdict.Clean, "exerciser", length);
        }

        var composite = new CompositeUploadScanner(
            [
                new StubNamedDetailedScanner("e1", ExerciseViewStreamAsync),
                new StubNamedDetailedScanner("e2", ExerciseViewStreamAsync),
            ],
            new CompositeUploadScannerOptions { ExecutionMode = UploadExecutionMode.Parallel });

        await using (var fs = File.OpenRead(filePath))
        {
            var fsResult = await composite.ScanDetailedAsync(fs, payload.Length, ct);
            fsResult.Verdict.Should().Be(ScanVerdict.Clean);
        }

        using (var wrapper = new SeekableWrapperStream(payload))
        {
            var syncResult = await composite.ScanDetailedAsync(wrapper, payload.Length, ct);
            syncResult.Verdict.Should().Be(ScanVerdict.Clean);
        }
    }

    [Fact]
    public async Task StorageAdaptersMapCompositeReceiptsCapabilitiesAndErrorsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        Action nullWrite = () => _ = new StorageUploadAdapter(null!);
        nullWrite.Should().ThrowExactly<ArgumentNullException>();
        Action nullRead = () => _ = new StorageDownloadAdapter(null!);
        nullRead.Should().ThrowExactly<ArgumentNullException>();

        var writeMock = new Mock<IWriteStorage>(MockBehavior.Strict);
        writeMock.SetupGet(w => w.StoreName).Returns("primary");
        var layer0Receipt = new StorageWriteReceipt("id-1", "v1")
        {
            Targets =
            [
                new StorageTargetWriteReceipt("t1", true, new StorageWriteReceipt("sub-1", "sv1")),
                new StorageTargetWriteReceipt("t2", false, null, "offline"),
            ],
        };
        writeMock
            .Setup(w => w.WriteAsync(It.IsAny<StorageWriteRequest>(), It.IsAny<Stream>(), ct))
            .ReturnsAsync(layer0Receipt);
        writeMock
            .Setup(w => w.DeleteAsync(It.IsAny<StorageWriteReceipt>(), ct))
            .Returns(Task.CompletedTask);

        var uploadAdapter = new StorageUploadAdapter(writeMock.Object);
        uploadAdapter.InnerStorage.Should().BeSameAs(writeMock.Object);

        var file = new ValidatedUpload(Guid.NewGuid().ToString("N"), new IncomingUpload("file", "a.txt"), "text/plain", 3);
        using var data = new MemoryStream(Encoding.UTF8.GetBytes("abc"));
        var receipt = await uploadAdapter.StoreAsync(file, data, ct);
        receipt.Targets.Should().HaveCount(2);
        receipt.GetTargetReceipt("t1")!.Id.Should().Be("sub-1");

        await uploadAdapter.DeleteAsync(receipt, ct);
        writeMock.Verify(
            w => w.DeleteAsync(It.Is<StorageWriteReceipt>(r => r.Targets != null && r.Targets.Count == 2), ct),
            Times.Once);

        var readMock = new Mock<IReadStorage>(MockBehavior.Strict);
        readMock
            .Setup(r => r.OpenReadAsync(It.IsAny<StorageReadRequest>(), ct))
            .ReturnsAsync(() => new StorageReadResult(new MemoryStream(Encoding.UTF8.GetBytes("abc")), 3, "text/plain"));

        var downloadAdapter = new StorageDownloadAdapter(readMock.Object);
        downloadAdapter.InnerStorage.Should().BeSameAs(readMock.Object);
        downloadAdapter.TryGetCapability<IReadStorage>(out var resolvedRead).Should().BeTrue();
        resolvedRead.Should().BeSameAs(readMock.Object);

        var req = new DownloadRequest("id-1") { Targets = receipt.Targets };
        await using (var dl = await downloadAdapter.OpenReadAsync(req, ct))
        {
            dl.Length.Should().Be(3);
        }

        var errorPairs = new (StorageError Source, DownloadError Expected)[]
        {
            (StorageError.InvalidRequest, DownloadError.InvalidRequest),
            (StorageError.InvalidObjectKey, DownloadError.InvalidRequest),
            (StorageError.NotFound, DownloadError.NotFound),
            (StorageError.PreconditionFailed, DownloadError.PreconditionFailed),
            (StorageError.RangeNotSatisfiable, DownloadError.RangeNotSatisfiable),
            (StorageError.UnsupportedRange, DownloadError.UnsupportedRange),
            (StorageError.Unavailable, DownloadError.Unavailable),
        };
        foreach (var (sourceError, expectedError) in errorPairs)
        {
            var errRead = new Mock<IReadStorage>(MockBehavior.Strict);
            errRead
                .Setup(r => r.OpenReadAsync(It.IsAny<StorageReadRequest>(), ct))
                .ThrowsAsync(new StorageException(sourceError, "boom", totalLength: 100));
            var errAdapter = new StorageDownloadAdapter(errRead.Object);
            Func<Task> act = () => errAdapter.OpenReadAsync(new DownloadRequest("id-1"), ct);
            var ex = await act.Should().ThrowExactlyAsync<DownloadFailedException>();
            ex.Which.Error.Should().Be(expectedError);
            ex.Which.TotalLength.Should().Be(100);
        }
    }

    [Fact]
    public async Task UploadStagingExercisesWriterStreamAndDirectoryHelpersAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var missingDir = Path.Combine(_root, "does-not-exist");
        var staging = new UploadStaging(new UploadStagingOptions
        {
            Directory = missingDir,
            ByteBudget = 4 * 1024 * 1024,
            MaxConcurrent = 2,
            ComputeSha256 = true,
        });
        staging.RootDirectory.Should().Be(Path.GetFullPath(missingDir));
        staging.ComputesSha256.Should().BeTrue();
        staging.RemoveAbandonedWorkspaces(TimeSpan.FromHours(1)).Should().Be(0);

        var detector = new StubNamedMimeDetector(
            "d",
            (_, _, _) => ValueTask.FromResult(new UploadMimeDetectionResult("text/plain", ".txt", true)));
        var scanner = new StubNamedDetailedScanner(
            "s",
            (_, len, _) => Task.FromResult(new UploadScanResult(ScanVerdict.Clean, "s", len)));
        var storage = new Mock<IUploadStorage>(MockBehavior.Loose);
        storage
            .Setup(s => s.StoreAsync(It.IsAny<ValidatedUpload>(), It.IsAny<Stream>(), It.IsAny<IProgress<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorageReceipt("stored-1"));
        storage
            .Setup(s => s.StoreAsync(It.IsAny<ValidatedUpload>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorageReceipt("stored-1"));

        var pipeline = new UploadPipeline(
            staging,
            new UploadMimePolicy(detector, new UploadMimePolicyOptions { AllowedMimeTypes = ["text/plain"] }),
            scanner);

        var result = await pipeline.RunAsync(
            async (workspace, token) =>
            {
                var (_, stream) = workspace.CreateFile(new IncomingUpload("file", "first.txt"));
                stream.CanRead.Should().BeFalse();
                stream.CanSeek.Should().BeFalse();
                stream.CanWrite.Should().BeTrue();

                Action getPos = () => _ = stream.Position;
                getPos.Should().ThrowExactly<NotSupportedException>();
                Action setPos = () => stream.Position = 0;
                setPos.Should().ThrowExactly<NotSupportedException>();
                Action seek = () => stream.Seek(0, SeekOrigin.Begin);
                seek.Should().ThrowExactly<NotSupportedException>();
                Action setLen = () => stream.SetLength(1);
                setLen.Should().ThrowExactly<NotSupportedException>();
                Action read = () => _ = stream.Read(new byte[1], 0, 1);
                read.Should().ThrowExactly<NotSupportedException>();

                Action openSecond = () => workspace.CreateFile(new IncomingUpload("file", "second.txt"));
                openSecond.Should().ThrowExactly<UploadRejectedException>();

                WriteSyncPartsAndFlush(stream, "ab", "cd");
                var part3 = Encoding.UTF8.GetBytes("ef");
                await stream.WriteAsync(part3, 0, part3.Length, token);
                FlushSync(stream);
                await stream.FlushAsync(token);
                stream.Length.Should().Be(6);
                DisposeSync(stream);

                return [];
            },
            storage.Object,
            new UploadLimits { MaxFiles = 2, MaxFileBytes = 1024, MaxBatchBytes = 2048 },
            progress: null,
            ct);

        result.Files.Should().ContainSingle();
        result.Files[0].File.Length.Should().Be(6);
        result.Files[0].File.Sha256.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task CompositeDownloadStorageAndDownloadResultCoverValidationFailoverAndDisposeAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        Action empty = () => _ = new CompositeDownloadStorage([]);
        empty.Should().ThrowExactly<ArgumentException>();
        Action nullEntry = () => _ = new CompositeDownloadStorage([null!]);
        nullEntry.Should().ThrowExactly<ArgumentException>();

        var dlMock = new Mock<IDownloadStorage>(MockBehavior.Strict);
        Action dup = () => _ = new CompositeDownloadStorage(
        [
            new DownloadStorageTarget("a", dlMock.Object),
            new DownloadStorageTarget("a", dlMock.Object),
        ]);
        dup.Should().ThrowExactly<ArgumentException>();

        Action badFailover = () => _ = new CompositeDownloadStorage(
            [new DownloadStorageTarget("a", dlMock.Object)],
            new CompositeDownloadStorageOptions { FailoverErrors = new HashSet<DownloadError> { (DownloadError)999 } });
        badFailover.Should().ThrowExactly<ArgumentOutOfRangeException>();

        var noTargetComposite = new CompositeDownloadStorage([new DownloadStorageTarget("a", dlMock.Object)]);
        Func<Task> noneConfirmed = () => noTargetComposite.OpenReadAsync(
            new DownloadRequest("id-1") { Targets = [new StorageTargetReceipt("a", false, null, "failed")] },
            ct);
        (await noneConfirmed.Should().ThrowExactlyAsync<DownloadFailedException>())
            .Which.Error.Should().Be(DownloadError.NotFound);

        var nf1 = new Mock<IDownloadStorage>(MockBehavior.Strict);
        nf1.Setup(s => s.OpenReadAsync(It.IsAny<DownloadRequest>(), ct))
            .ThrowsAsync(new DownloadFailedException(DownloadError.NotFound, "missing 1"));
        var singleFail = new CompositeDownloadStorage([new DownloadStorageTarget("a", nf1.Object)]);
        Func<Task> singleAct = () => singleFail.OpenReadAsync(new DownloadRequest("id-1"), ct);
        (await singleAct.Should().ThrowExactlyAsync<DownloadFailedException>())
            .Which.Message.Should().Be("missing 1");

        var nf2 = new Mock<IDownloadStorage>(MockBehavior.Strict);
        nf2.Setup(s => s.OpenReadAsync(It.IsAny<DownloadRequest>(), ct))
            .ThrowsAsync(new DownloadFailedException(DownloadError.NotFound, "missing 2"));
        var allNotFound = new CompositeDownloadStorage(
        [
            new DownloadStorageTarget("a", nf1.Object),
            new DownloadStorageTarget("b", nf2.Object),
        ],
        new CompositeDownloadStorageOptions
        {
            OnFailover = _ => throw new InvalidOperationException("telemetry error"),
        });
        Func<Task> allNfAct = () => allNotFound.OpenReadAsync(new DownloadRequest("id-1"), ct);
        (await allNfAct.Should().ThrowExactlyAsync<DownloadFailedException>())
            .Which.Error.Should().Be(DownloadError.NotFound);

        var unexpected = new Mock<IDownloadStorage>(MockBehavior.Strict);
        unexpected.Setup(s => s.OpenReadAsync(It.IsAny<DownloadRequest>(), ct))
            .ThrowsAsync(new IOException("network reset"));
        var mixedFail = new CompositeDownloadStorage(
        [
            new DownloadStorageTarget("a", unexpected.Object),
            new DownloadStorageTarget("b", nf2.Object),
        ],
        new CompositeDownloadStorageOptions { FailoverOnUnexpectedException = true });
        Func<Task> mixedAct = () => mixedFail.OpenReadAsync(new DownloadRequest("id-1"), ct);
        (await mixedAct.Should().ThrowExactlyAsync<DownloadFailedException>())
            .Which.Error.Should().Be(DownloadError.Unavailable);

    }

    [Fact]
    public void DownloadResultCoversValidationAndSynchronousDispose()
    {
        Action nullContent = () => _ = new DownloadResult(null!, new DownloadResultOptions());
        nullContent.Should().ThrowExactly<ArgumentNullException>();
        Action unreadable = () => _ = new DownloadResult(new NonReadableStream(), new DownloadResultOptions());
        unreadable.Should().ThrowExactly<ArgumentException>();
        Action negLen = () => _ = new DownloadResult(new MemoryStream(), new DownloadResultOptions { Length = -1 });
        negLen.Should().ThrowExactly<ArgumentOutOfRangeException>();

        var syncDisposed = 0;
        var resSync = new DownloadResult(
            new MemoryStream(),
            new DownloadResultOptions { Dispose = () => syncDisposed++ });
        resSync.Dispose();
        resSync.Dispose();
        syncDisposed.Should().Be(1);

        var asyncDisposed = 0;
        var resAsyncFallback = new DownloadResult(
            new MemoryStream(),
            new DownloadResultOptions
            {
                DisposeAsync = () =>
                {
                    asyncDisposed++;
                    return ValueTask.CompletedTask;
                },
            });
        resAsyncFallback.Dispose();
        asyncDisposed.Should().Be(1);
    }

    private static void ReadSyncPrefix(
        Stream view,
        string expected)
    {
        var buf = new byte[expected.Length];
        view.Read(buf, 0, buf.Length).Should().Be(expected.Length);
        Encoding.UTF8.GetString(buf).Should().Be(expected);
    }

    private static void WriteSyncPartsAndFlush(
        Stream stream,
        string part1Text,
        string part2Text)
    {
        var part1 = Encoding.UTF8.GetBytes(part1Text);
        stream.Write(part1, 0, part1.Length);
        stream.Write(Encoding.UTF8.GetBytes(part2Text).AsSpan());
    }

    private static void FlushSync(Stream stream) => stream.Flush();

    private static void DisposeSync(IDisposable disposable) => disposable.Dispose();

    [Fact]
    public void ServerSideCopyPromotionStrategyChecksModeAndStoreName()
    {
        var strategy = new ServerSideCopyPromotionStrategy();
        var file = new ValidatedUpload(Guid.NewGuid().ToString("N"), new IncomingUpload("file", "a.txt"), "text/plain", 4);
        var jobFile = new UploadJobFile(file, new StorageReceipt("q-1"));

        var qStore = new Mock<IWriteStorage>(MockBehavior.Strict);
        qStore.As<IServerSideCopyStorage>().SetupGet(s => s.StoreName).Returns("s3-bucket");
        var dSame = new Mock<IWriteStorage>(MockBehavior.Strict);
        dSame.As<IServerSideCopyStorage>().SetupGet(s => s.StoreName).Returns("s3-bucket");
        var dOther = new Mock<IWriteStorage>(MockBehavior.Strict);
        dOther.As<IServerSideCopyStorage>().SetupGet(s => s.StoreName).Returns("other-bucket");

        var qAdapter = new StorageUploadAdapter(qStore.Object);
        var dSameAdapter = new StorageUploadAdapter(dSame.Object);
        var dOtherAdapter = new StorageUploadAdapter(dOther.Object);

        var tagJob = new UploadJob
        {
            JobId = Guid.NewGuid(),
            OwnerId = "owner",
            Mode = UploadJobMode.CloudAsync,
            Status = UploadJobStatus.PendingScan,
            PipelineName = "default",
            QuarantineTargetName = "quarantine",
            DestinationTargetName = "destination",
            Files = [jobFile],
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            PromotionMode = UploadPromotionMode.TagInPlace,
        };
        strategy.CanPromote(new UploadPromotionContext(tagJob, jobFile, qAdapter, null, dSameAdapter)).Should().BeFalse();

        var copyJob = tagJob with { PromotionMode = UploadPromotionMode.CopyAndDelete };
        strategy.CanPromote(new UploadPromotionContext(copyJob, jobFile, qAdapter, null, dSameAdapter)).Should().BeTrue();
        strategy.CanPromote(new UploadPromotionContext(copyJob, jobFile, qAdapter, null, dOtherAdapter)).Should().BeFalse();
    }

    private static async Task<StorageReceipt> StoreAndReportAsync(
        Stream source,
        IProgress<long> progress,
        CancellationToken token)
    {
        var buf = new byte[4];
        var read = await source.ReadAsync(buf, token);
        progress.Report(read);
        progress.Report(read);
        return new StorageReceipt("r-" + Guid.NewGuid().ToString("N"));
    }

    private static async Task<StorageReceipt> DelayStoreAsync(
        TaskCompletionSource started,
        CancellationToken token)
    {
        started.TrySetResult();
        await Task.Delay(TimeSpan.FromSeconds(10), token);
        return new StorageReceipt("slow");
    }

    private static async Task<StorageReceipt> WaitAndFailStoreAsync(
        TaskCompletionSource started,
        CancellationToken token)
    {
        await started.Task.WaitAsync(token);
        throw new IOException("primary down");
    }
}
