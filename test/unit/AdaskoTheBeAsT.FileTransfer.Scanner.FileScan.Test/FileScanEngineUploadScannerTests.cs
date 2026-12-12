using AdaskoTheBeAsT.FileScan.Abstractions;
using AdaskoTheBeAsT.FileScan.Contracts;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using FileScanVerdict = AdaskoTheBeAsT.FileScan.Contracts.ScanVerdict;
using TransferScanVerdict = AdaskoTheBeAsT.FileTransfer.ScanVerdict;

namespace AdaskoTheBeAsT.FileTransfer.Scanner.FileScan.Test;

public sealed class FileScanEngineUploadScannerTests
{
    [Fact]
    public void RejectsInvalidEngineOrOptions()
    {
        Action nullEngine = () => _ = new FileScanEngineUploadScanner(null!);
        nullEngine.Should().ThrowExactly<ArgumentNullException>();

        var zeroCapEngine = new Mock<IScanEngine>(MockBehavior.Strict);
        zeroCapEngine.SetupGet(e => e.MaximumFileBytes).Returns(0);
        Action badCap = () => _ = new FileScanEngineUploadScanner(zeroCapEngine.Object);
        badCap.Should().ThrowExactly<ArgumentOutOfRangeException>();

        var validEngine = new Mock<IScanEngine>(MockBehavior.Strict);
        validEngine.SetupGet(e => e.MaximumFileBytes).Returns(1024 * 1024);

        Action zeroMax = () => _ = new FileScanEngineUploadScanner(
            validEngine.Object,
            new FileScanEngineUploadScannerOptions { MaximumFileBytes = 0 });
        zeroMax.Should().ThrowExactly<ArgumentOutOfRangeException>();

        Action overMax = () => _ = new FileScanEngineUploadScanner(
            validEngine.Object,
            new FileScanEngineUploadScannerOptions { MaximumFileBytes = UploadLimits.MaximumFileBytes + 1 });
        overMax.Should().ThrowExactly<ArgumentOutOfRangeException>();

        Action zeroTimeout = () => _ = new FileScanEngineUploadScanner(
            validEngine.Object,
            new FileScanEngineUploadScannerOptions { Timeout = TimeSpan.Zero });
        zeroTimeout.Should().ThrowExactly<ArgumentOutOfRangeException>();

        Action hugeTimeout = () => _ = new FileScanEngineUploadScanner(
            validEngine.Object,
            new FileScanEngineUploadScannerOptions { Timeout = TimeSpan.FromMinutes(61) });
        hugeTimeout.Should().ThrowExactly<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void EffectiveMaximumFileBytesTakesStrictestLimit()
    {
        var engine = new Mock<IScanEngine>(MockBehavior.Strict);
        engine.SetupGet(e => e.MaximumFileBytes).Returns(10L * 1024 * 1024);

        var uncapped = new FileScanEngineUploadScanner(engine.Object);
        uncapped.MaximumFileBytes.Should().Be(10L * 1024 * 1024);

        var tighterOption = new FileScanEngineUploadScanner(
            engine.Object,
            new FileScanEngineUploadScannerOptions { MaximumFileBytes = 2L * 1024 * 1024 });
        tighterOption.MaximumFileBytes.Should().Be(2L * 1024 * 1024);

        var looserOption = new FileScanEngineUploadScanner(
            engine.Object,
            new FileScanEngineUploadScannerOptions { MaximumFileBytes = 50L * 1024 * 1024 });
        looserOption.MaximumFileBytes.Should().Be(10L * 1024 * 1024);

        var hugeEngine = new Mock<IScanEngine>(MockBehavior.Strict);
        hugeEngine.SetupGet(e => e.MaximumFileBytes).Returns(UploadLimits.MaximumFileBytes + 1024);
        var clamped = new FileScanEngineUploadScanner(hugeEngine.Object);
        clamped.MaximumFileBytes.Should().Be(UploadLimits.MaximumFileBytes);
    }

    [Fact]
    public async Task RefusesZeroOrOversizedLengthWithoutInvokingEngine()
    {
        var engine = new Mock<IScanEngine>(MockBehavior.Strict);
        engine.SetupGet(e => e.MaximumFileBytes).Returns(10);

        var scanner = new FileScanEngineUploadScanner(engine.Object);
        using var source = new MemoryStream([1, 2, 3]);
        var token = TestContext.Current.CancellationToken;

        (await scanner.ScanAsync(source, 0, token)).Should().Be(TransferScanVerdict.Incomplete);
        (await scanner.ScanAsync(source, 11, token)).Should().Be(TransferScanVerdict.Incomplete);
        (await scanner.ScanStagedFileAsync(
            new StagedScanFile("f", Path.Combine(Path.GetTempPath(), "f"), "f", 11),
            token)).Should().Be(TransferScanVerdict.Incomplete);
        source.Position.Should().Be(0);
    }

    [Fact]
    public async Task MapsAllEngineVerdictsAndPartialScannedBytesFailClosed()
    {
        var engine = new Mock<IScanEngine>(MockBehavior.Strict);
        engine.SetupGet(e => e.MaximumFileBytes).Returns(1024);

        var scanOptions = new ScanEngineOptions { FastScan = true };
        var scanner = new FileScanEngineUploadScanner(
            engine.Object,
            new FileScanEngineUploadScannerOptions { ScanOptions = scanOptions });
        using var source = new MemoryStream("hello"u8.ToArray());
        var token = TestContext.Current.CancellationToken;

        engine
            .Setup(e => e.ScanStreamAsync(
                It.IsAny<Stream>(),
                5,
                It.Is<ScanEngineOptions>(o => o.FastScan == true),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildResult(FileScanVerdict.Clean, scannedBytes: 5));
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Clean);

        engine
            .Setup(e => e.ScanStreamAsync(
                It.IsAny<Stream>(),
                5,
                It.IsAny<ScanEngineOptions?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildResult(FileScanVerdict.Clean, scannedBytes: 3));
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Incomplete);

        engine
            .Setup(e => e.ScanStreamAsync(
                It.IsAny<Stream>(),
                5,
                It.IsAny<ScanEngineOptions?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildResult(FileScanVerdict.Infected, scannedBytes: 5));
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Infected);

        engine
            .Setup(e => e.ScanStreamAsync(
                It.IsAny<Stream>(),
                5,
                It.IsAny<ScanEngineOptions?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildResult(FileScanVerdict.Incomplete, scannedBytes: 5));
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Incomplete);

        engine
            .Setup(e => e.ScanStreamAsync(
                It.IsAny<Stream>(),
                5,
                It.IsAny<ScanEngineOptions?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuildResult(FileScanVerdict.Failed, scannedBytes: 5));
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Unavailable);

        engine
            .Setup(e => e.ScanStreamAsync(
                It.IsAny<Stream>(),
                5,
                It.IsAny<ScanEngineOptions?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScanEngineResult)null!);
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Unavailable);
    }

    [Fact]
    public async Task ScanStagedFileUsesLocalFileFastPathByDefaultAndStreamsWhenDisabled()
    {
        var token = TestContext.Current.CancellationToken;
        var tempFile = Path.Combine(Path.GetTempPath(), $"fs-engine-staged-{Guid.NewGuid():N}.txt");
        await File.WriteAllBytesAsync(tempFile, "hello"u8.ToArray(), token);

        try
        {
            var staged = new StagedScanFile("doc1", tempFile, "upload/doc1", 5);

            var fastEngine = new Mock<IScanEngine>(MockBehavior.Strict);
            fastEngine.SetupGet(e => e.MaximumFileBytes).Returns(1024);
            fastEngine
                .Setup(e => e.ScanLocalFileAsync(
                    tempFile,
                    5,
                    It.IsAny<ScanEngineOptions?>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(BuildResult(FileScanVerdict.Clean, scannedBytes: 5));

            var fastScanner = new FileScanEngineUploadScanner(fastEngine.Object);
            (await fastScanner.ScanStagedFileAsync(staged, token)).Should().Be(TransferScanVerdict.Clean);
            fastEngine.VerifyAll();

            var streamEngine = new Mock<IScanEngine>(MockBehavior.Strict);
            streamEngine.SetupGet(e => e.MaximumFileBytes).Returns(1024);
            streamEngine
                .Setup(e => e.ScanStreamAsync(
                    It.IsAny<Stream>(),
                    5,
                    It.IsAny<ScanEngineOptions?>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(BuildResult(FileScanVerdict.Infected, scannedBytes: 5));

            var streamScanner = new FileScanEngineUploadScanner(
                streamEngine.Object,
                new FileScanEngineUploadScannerOptions { UseLocalFileFastPath = false });
            (await streamScanner.ScanStagedFileAsync(staged, token)).Should().Be(TransferScanVerdict.Infected);
            streamEngine.VerifyAll();
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task MapsEngineExceptionsFailClosedAndHonorsCallerCancellation()
    {
        var engine = new Mock<IScanEngine>(MockBehavior.Strict);
        engine.SetupGet(e => e.MaximumFileBytes).Returns(1024);

        var scanner = new FileScanEngineUploadScanner(
            engine.Object,
            new FileScanEngineUploadScannerOptions { Timeout = TimeSpan.FromMilliseconds(150) });
        using var source = new MemoryStream("hello"u8.ToArray());
        var token = TestContext.Current.CancellationToken;

        engine.Setup(e => e.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FileScanPayloadTooLargeException("Too big"));
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Incomplete);

        engine.Setup(e => e.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidDataException("Short read"));
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Incomplete);

        engine.Setup(e => e.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FileScanStagingBusyException("Spool busy"));
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Unavailable);

        engine.Setup(e => e.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Transient I/O failure"));
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Unavailable);

        using var callerCts = new CancellationTokenSource();
        await callerCts.CancelAsync();
        Func<Task> canceledAct = () => scanner.ScanAsync(source, 5, callerCts.Token);
        await canceledAct.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void WiresEngineDiExtensionsIncludingTypedFactoryAndKeyedRegistrations()
    {
        var stubEngine = new StubScanEngine(maxBytes: 6 * 1024 * 1024);
        var services = new ServiceCollection();
        services.AddSingleton(stubEngine);
        services.AddSingleton<IScanEngine>(stubEngine);
        services.AddFileScanEngineUploadScanner(
            "keyed-engine",
            new FileScanEngineUploadScannerOptions { MaximumFileBytes = 2 * 1024 * 1024 });

        services.AddFileTransfer(ft => ft
            .AddPipeline(
                "default-engine",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.GetTempPath() })
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector(_ => new StubDetector())
                    .UseFileScanEngine())
            .AddPipeline(
                "typed-engine",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.GetTempPath() })
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector(_ => new StubDetector())
                    .AddFileScanEngine<StubScanEngine>(
                        new FileScanEngineUploadScannerOptions { MaximumFileBytes = 4 * 1024 * 1024 }))
            .AddPipeline(
                "factory-engine",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.GetTempPath() })
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector(_ => new StubDetector())
                    .UseFileScanEngine(
                        sp => sp.GetRequiredService<StubScanEngine>(),
                        new FileScanEngineUploadScannerOptions { MaximumFileBytes = 3 * 1024 * 1024 }))
            .AddPipeline(
                "null-factory",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.GetTempPath() })
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector(_ => new StubDetector())
                    .UseFileScanEngine(_ => null!)));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var keyed = provider.GetRequiredKeyedService<IUploadScanner>("keyed-engine");
        keyed.Should().BeOfType<FileScanEngineUploadScanner>();
        keyed.MaximumFileBytes.Should().Be(2 * 1024 * 1024);

        provider.GetRequiredKeyedService<UploadPipeline>("default-engine").EffectiveLimits(new()).MaxFileBytes
            .Should().Be(6 * 1024 * 1024);
        provider.GetRequiredKeyedService<UploadPipeline>("typed-engine").EffectiveLimits(new()).MaxFileBytes
            .Should().Be(4 * 1024 * 1024);
        provider.GetRequiredKeyedService<UploadPipeline>("factory-engine").EffectiveLimits(new()).MaxFileBytes
            .Should().Be(3 * 1024 * 1024);

        Action resolveNull = () => _ = provider.GetRequiredKeyedService<UploadPipeline>("null-factory");
        resolveNull.Should().ThrowExactly<InvalidOperationException>();
    }

    private static ScanEngineResult BuildResult(
        FileScanVerdict verdict,
        long scannedBytes) =>
        new(
            EngineName: "stub",
            Verdict: verdict,
            ScannedBytes: scannedBytes,
            EngineVersion: "1.0",
            RulesOrDatabaseVersion: "1",
            Findings: []);

    private sealed class StubScanEngine(long maxBytes) : IScanEngine
    {
        public string EngineName => "stub";

        public long MaximumFileBytes { get; } = maxBytes;

        public bool SupportsTrustedLocalFilePath => false;

        public Task<ScanEngineHealth> CheckHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ScanEngineHealth(EngineName, IsHealthy: true));

        public Task<ScanEngineResult> ScanStreamAsync(
            Stream source,
            long? expectedLength = null,
            ScanEngineOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(BuildResult(FileScanVerdict.Clean, expectedLength ?? 0));

        public Task<ScanEngineResult> ScanLocalFileAsync(
            string trustedCanonicalPath,
            long expectedLength,
            ScanEngineOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(BuildResult(FileScanVerdict.Clean, expectedLength));
    }

    private sealed class StubDetector : IUploadMimeDetector
    {
        public ValueTask<string?> DetectAsync(
            Stream source,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<string?>("text/plain");
    }
}
