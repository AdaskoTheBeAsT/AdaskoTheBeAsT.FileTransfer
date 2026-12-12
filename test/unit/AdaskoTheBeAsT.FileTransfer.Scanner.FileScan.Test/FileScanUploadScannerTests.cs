using System.Net;
using System.Text.Json;
using AdaskoTheBeAsT.FileScan.Client.Http;
using AdaskoTheBeAsT.FileScan.Contracts;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Polly.Timeout;
using FileScanVerdict = AdaskoTheBeAsT.FileScan.Contracts.ScanVerdict;
using TransferScanVerdict = AdaskoTheBeAsT.FileTransfer.ScanVerdict;

namespace AdaskoTheBeAsT.FileTransfer.Scanner.FileScan.Test;

public sealed class FileScanUploadScannerTests
{
    [Theory]
    [InlineData("", 1024, 10)]
    [InlineData("not-a-uri", 1024, 10)]
    [InlineData("ftp://filescan.local:8080", 1024, 10)]
    public void RejectsInvalidUrlsInStandaloneConstructor(
        string url,
        long maximumFileBytes,
        int timeoutSeconds)
    {
        Action create = () => _ = new FileScanUploadScanner(
            new FileScanUploadScannerOptions
            {
                Url = url,
                MaximumFileBytes = maximumFileBytes,
                Timeout = TimeSpan.FromSeconds(timeoutSeconds),
            });

        create.Should().ThrowExactly<ArgumentException>();
    }

    [Theory]
    [InlineData(0, 10, 5, 0)]
    [InlineData(2_147_483_649L, 10, 5, 0)]
    [InlineData(1024, 0, 5, 0)]
    [InlineData(1024, 3601, 5, 0)]
    [InlineData(1024, 10, 0, 0)]
    [InlineData(1024, 10, 5, -1)]
    public void RejectsOutOfRangeOptions(
        long maximumFileBytes,
        int timeoutSeconds,
        int connectTimeoutSeconds,
        long maxRetryableBytes)
    {
        var mockClient = new Mock<IFileScanScannerClient>(MockBehavior.Strict);
        Action create = () => _ = new FileScanUploadScanner(
            mockClient.Object,
            new FileScanUploadScannerOptions
            {
                MaximumFileBytes = maximumFileBytes,
                Timeout = TimeSpan.FromSeconds(timeoutSeconds),
                ConnectTimeout = TimeSpan.FromSeconds(connectTimeoutSeconds),
                MaxRetryableContentBytes = maxRetryableBytes,
            });

        create.Should().ThrowExactly<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task RefusesZeroOrOversizedDeclaredLengthWithoutCallingClient()
    {
        var mockClient = new Mock<IFileScanScannerClient>(MockBehavior.Strict);
        using var scanner = new FileScanUploadScanner(
            mockClient.Object,
            new FileScanUploadScannerOptions
            {
                MaximumFileBytes = 10,
            });
        using var source = new MemoryStream([1, 2, 3]);

        (await scanner.ScanAsync(source, 0, TestContext.Current.CancellationToken)).Should()
            .Be(TransferScanVerdict.Incomplete);
        (await scanner.ScanAsync(source, 11, TestContext.Current.CancellationToken)).Should()
            .Be(TransferScanVerdict.Incomplete);
        source.Position.Should().Be(0);
    }

    [Fact]
    public async Task MapsCleanInfectedIncompleteFailedAndPartialScannedBytesVerdicts()
    {
        var scanOptions = new ScanEngineOptions { FastScan = true };
        var mockClient = new Mock<IFileScanScannerClient>(MockBehavior.Strict);
        mockClient
            .Setup(c => c.ScanStreamAsync(
                It.IsAny<Stream>(),
                5,
                It.Is<ScanEngineOptions>(o => o.FastScan == true),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new ScanResponse
                {
                    Verdict = FileScanVerdict.Clean,
                    ScannedBytes = 5
                });

        using var scanner = new FileScanUploadScanner(
            mockClient.Object,
            new FileScanUploadScannerOptions
            {
                MaximumFileBytes = 1024,
                ScanOptions = scanOptions,
            });
        using var source = new MemoryStream("hello"u8.ToArray());
        var token = TestContext.Current.CancellationToken;

        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Clean);

        // Partial ScannedBytes -> Incomplete (fail closed).
        mockClient
            .Setup(c => c.ScanStreamAsync(
                It.IsAny<Stream>(),
                5,
                It.IsAny<ScanEngineOptions?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new ScanResponse
                {
                    Verdict = FileScanVerdict.Clean,
                    ScannedBytes = 3
                });
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Incomplete);

        // Infected -> Infected.
        mockClient
            .Setup(c => c.ScanStreamAsync(
                It.IsAny<Stream>(),
                5,
                It.IsAny<ScanEngineOptions?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new ScanResponse
                {
                    Verdict = FileScanVerdict.Infected,
                    ScannedBytes = 5
                });
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Infected);

        // Incomplete -> Incomplete.
        mockClient
            .Setup(c => c.ScanStreamAsync(
                It.IsAny<Stream>(),
                5,
                It.IsAny<ScanEngineOptions?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new ScanResponse
                {
                    Verdict = FileScanVerdict.Incomplete,
                    ScannedBytes = 5
                });
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Incomplete);

        // Failed -> Unavailable.
        mockClient
            .Setup(c => c.ScanStreamAsync(
                It.IsAny<Stream>(),
                5,
                It.IsAny<ScanEngineOptions?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new ScanResponse
                {
                    Verdict = FileScanVerdict.Failed,
                    ScannedBytes = 5
                });
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Unavailable);

        // Null response -> Unavailable.
        mockClient
            .Setup(c => c.ScanStreamAsync(
                It.IsAny<Stream>(),
                5,
                It.IsAny<ScanEngineOptions?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScanResponse)null!);
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Unavailable);
    }

    [Fact]
    public async Task ScanReferenceVerifiesVersionAndLengthFailClosed()
    {
        var mockClient = new Mock<IFileScanScannerClient>(MockBehavior.Strict);
        using var scanner = new FileScanUploadScanner(
            mockClient.Object,
            new FileScanUploadScannerOptions
            {
                MaximumFileBytes = 1024,
            });
        var token = TestContext.Current.CancellationToken;

        mockClient
            .Setup(c => c.ScanReferenceAsync(
                It.Is<ScanReferenceRequest>(r =>
                    r.StoreName == "quarantine" && r.ObjectKey == "a/b.bin" && r.ExpectedVersion == "v1" &&
                    r.ExpectedLength == 12),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new ReferenceScanResult
                {
                    StoreName = "quarantine",
                    ObjectKey = "a/b.bin",
                    ScannedVersion = "v1",
                    ScannedBytes = 12,
                    Verdict = FileScanVerdict.Clean,
                });
        (await scanner.ScanReferenceAsync("quarantine", "a/b.bin", "v1", 12, token)).Should()
            .Be(TransferScanVerdict.Clean);

        // Version mismatch -> Incomplete (TOCTOU protection).
        mockClient
            .Setup(c => c.ScanReferenceAsync(It.IsAny<ScanReferenceRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new ReferenceScanResult
                {
                    StoreName = "quarantine",
                    ObjectKey = "a/b.bin",
                    ScannedVersion = "v2",
                    ScannedBytes = 12,
                    Verdict = FileScanVerdict.Clean,
                });
        (await scanner.ScanReferenceAsync("quarantine", "a/b.bin", "v1", 12, token)).Should()
            .Be(TransferScanVerdict.Incomplete);

        // Infected reference -> Infected.
        mockClient
            .Setup(c => c.ScanReferenceAsync(It.IsAny<ScanReferenceRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new ReferenceScanResult
                {
                    StoreName = "quarantine",
                    ObjectKey = "a/b.bin",
                    ScannedVersion = "v1",
                    ScannedBytes = 12,
                    Verdict = FileScanVerdict.Infected,
                });
        (await scanner.ScanReferenceAsync("quarantine", "a/b.bin", "v1", 12, token)).Should()
            .Be(TransferScanVerdict.Infected);
    }

    [Fact]
    public async Task MapsTransportExceptionsFailClosedAndHonorsCallerCancellation()
    {
        var mockClient = new Mock<IFileScanScannerClient>(MockBehavior.Strict);
        using var scanner = new FileScanUploadScanner(
            mockClient.Object,
            new FileScanUploadScannerOptions
            {
                MaximumFileBytes = 1024,
                Timeout = TimeSpan.FromMilliseconds(100),
            });
        using var source = new MemoryStream("hello"u8.ToArray());
        var token = TestContext.Current.CancellationToken;

        mockClient.Setup(c => c.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Too large", null, HttpStatusCode.RequestEntityTooLarge));
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Incomplete);

        mockClient.Setup(c => c.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Worker down", null, HttpStatusCode.ServiceUnavailable));
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Unavailable);

        mockClient.Setup(c => c.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutRejectedException("Polly timeout"));
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Unavailable);

        mockClient.Setup(c => c.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new JsonException("Malformed JSON"));
        (await scanner.ScanAsync(source, 5, token)).Should().Be(TransferScanVerdict.Unavailable);

        using var callerCts = new CancellationTokenSource();
        await callerCts.CancelAsync();
        Func<Task> canceledAct = () => scanner.ScanAsync(source, 5, callerCts.Token);
        await canceledAct.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void WiresStandaloneDiClientAndKeyedRegistration()
    {
        var mockClient = new Mock<IFileScanScannerClient>(MockBehavior.Strict);
        var services = new ServiceCollection();
        services.AddSingleton(mockClient.Object);
        services.AddFileScanUploadScanner(
            "keyed-direct",
            new FileScanUploadScannerOptions
            {
                Url = "http://127.0.0.1:8080",
                MaximumFileBytes = 2 * 1024 * 1024,
            });
        services.AddFileTransfer(ft => ft
            .AddPipeline(
                "standalone",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.GetTempPath() })
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector(_ => new StubDetector())
                    .UseFileScanScanner(
                        new FileScanUploadScannerOptions
                        {
                            Url = "http://127.0.0.1:8080",
                            MaximumFileBytes = 4 * 1024 * 1024,
                        }))
            .AddPipeline(
                "di-client",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.GetTempPath() })
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector(_ => new StubDetector())
                    .UseFileScanScanner(
                        new FileScanUploadScannerOptions
                        {
                            MaximumFileBytes = 3 * 1024 * 1024,
                        }))
            .AddPipeline(
                "null-factory",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.GetTempPath() })
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector(_ => new StubDetector())
                    .UseFileScanScanner(_ => null!)));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        provider.GetRequiredKeyedService<IUploadScanner>("keyed-direct").Should().BeOfType<FileScanUploadScanner>();
        provider.GetRequiredKeyedService<UploadPipeline>("standalone").EffectiveLimits(new()).MaxFileBytes.Should()
            .Be(4 * 1024 * 1024);
        provider.GetRequiredKeyedService<UploadPipeline>("di-client").EffectiveLimits(new()).MaxFileBytes.Should()
            .Be(3 * 1024 * 1024);

        Action resolveNull = () => _ = provider.GetRequiredKeyedService<UploadPipeline>("null-factory");
        resolveNull.Should().ThrowExactly<InvalidOperationException>();
    }

    [Fact]
    public async Task ScanStagedFileAsync_WhenStagedStoreNameConfigured_UsesScanReferenceFastPathAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var mockClient = new Mock<AdaskoTheBeAsT.FileScan.Client.Http.IFileScanScannerClient>(MockBehavior.Strict);
        mockClient
            .Setup(c => c.ScanReferenceAsync(
                Moq.It.Is<AdaskoTheBeAsT.FileScan.Contracts.ScanReferenceRequest>(r =>
                    r.StoreName == "staging-ro"
                    && r.ObjectKey == "upload-xyz/doc1"
                    && r.ExpectedLength == 128),
                Moq.It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new AdaskoTheBeAsT.FileScan.Contracts.ReferenceScanResult
                {
                    StoreName = "staging-ro",
                    ObjectKey = "upload-xyz/doc1",
                    Verdict = AdaskoTheBeAsT.FileScan.Contracts.ScanVerdict.Clean,
                    ScannedBytes = 128,
                });

        using var scanner = new FileScanUploadScanner(
            mockClient.Object,
            new FileScanUploadScannerOptions
            {
                MaximumFileBytes = 1024 * 1024,
                StagedStoreName = "staging-ro",
            });

        var verdict = await scanner.ScanStagedFileAsync(
            new StagedScanFile("doc1", Path.Combine(Path.GetTempPath(), "upload-xyz", "doc1"), "upload-xyz/doc1", 128),
            ct);

        verdict.Should().Be(ScanVerdict.Clean);
        mockClient.VerifyAll();
    }

    private sealed class StubDetector : IUploadMimeDetector
    {
        public ValueTask<string?> DetectAsync(
            Stream source,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<string?>("text/plain");
    }
}
