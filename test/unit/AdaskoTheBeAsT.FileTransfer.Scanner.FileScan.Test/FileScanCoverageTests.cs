using System.Net;
using AdaskoTheBeAsT.FileScan.Abstractions;
using AdaskoTheBeAsT.FileScan.Client.Http;
using AdaskoTheBeAsT.FileScan.Contracts;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using FileScanVerdict = AdaskoTheBeAsT.FileScan.Contracts.ScanVerdict;
using TransferScanVerdict = AdaskoTheBeAsT.FileTransfer.ScanVerdict;

namespace AdaskoTheBeAsT.FileTransfer.Scanner.FileScan.Test;

public sealed class FileScanCoverageTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "ft-filescan-cov-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void ServiceCollectionExtensionsCoverAllUseAddAndKeyedOverloads()
    {
        var mockClient = new Mock<IFileScanScannerClient>(MockBehavior.Strict).Object;
        var stubEngine = new StubScanEngine();
        var mimeMock = new Mock<IUploadMimeDetector>(MockBehavior.Strict).Object;

        var services = new ServiceCollection();
        services.AddSingleton(mockClient);
        services.AddSingleton<IScanEngine>(stubEngine);
        services.AddSingleton(stubEngine);
        services.AddFileScanUploadScanner("keyed-http", new FileScanUploadScannerOptions { MaximumFileBytes = 1024 });
        services.AddFileScanEngineUploadScanner("keyed-engine", new FileScanEngineUploadScannerOptions { MaximumFileBytes = 1024 });

        services.AddFileTransfer(ft => ft
            .AddStaging("s", new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
            .AddPipeline(
                "p-multi",
                p => p
                    .UseStaging("s")
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector(_ => mimeMock)
                    .AddFileScanScanner(new FileScanUploadScannerOptions { MaximumFileBytes = 1024 })
                    .AddFileScanScanner(_ => new FileScanUploadScannerOptions
                    {
                        Url = "https://filescan.example.local",
                        MaximumFileBytes = 1024,
                        Authentication = new FileScanClientAuthenticationOptions
                        {
                            Enabled = true,
                            Authority = "https://auth.example.local",
                            TenantId = "tenant-1",
                            ClientId = "client-1",
                            ClientSecret = "secret",
                            UseManagedIdentity = false,
                            ManagedIdentityClientId = "mi-1",
                            Scope = "api://filescan/.default",
                            StaticBearerToken = "tok",
                        },
                        StagedStoreName = " staged-store ",
                    })
                    .AddFileScanEngine()
                    .AddFileScanEngine(_ => stubEngine)
                    .AddFileScanEngine<StubScanEngine>())
            .AddPipeline(
                "p-typed",
                p => p
                    .UseStaging("s")
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector(_ => mimeMock)
                    .UseFileScanEngine<StubScanEngine>()));

        using var sp = services.BuildServiceProvider(validateScopes: true);
        var keyedHttp = sp.GetRequiredKeyedService<IUploadScanner>("keyed-http").Should().BeOfType<FileScanUploadScanner>().Subject;
        keyedHttp.ScannerName.Should().Be("FileScan.Http");
        keyedHttp.Dispose();
        keyedHttp.Dispose();

        var keyedEngine = sp.GetRequiredKeyedService<IUploadScanner>("keyed-engine").Should().BeOfType<FileScanEngineUploadScanner>().Subject;
        keyedEngine.ScannerName.Should().Be("stub-engine");

        sp.GetRequiredKeyedService<UploadPipeline>("p-multi").Should().NotBeNull();
        sp.GetRequiredKeyedService<UploadPipeline>("p-typed").Should().NotBeNull();

        // Null-returning factory delegates throw InvalidOperationException upon resolution.
        var nullServices = new ServiceCollection();
        nullServices.AddFileTransfer(ft => ft
            .AddStaging("s", new UploadStagingOptions { Directory = Path.Combine(_root, "staging-null") })
            .AddPipeline(
                "null-http-use",
                p => p
                    .UseStaging("s")
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector(_ => mimeMock)
                    .UseFileScanScanner(_ => null!))
            .AddPipeline(
                "null-http-add",
                p => p
                    .UseStaging("s")
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector(_ => mimeMock)
                    .AddFileScanScanner(_ => null!))
            .AddPipeline(
                "null-eng-use",
                p => p
                    .UseStaging("s")
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector(_ => mimeMock)
                    .UseFileScanEngine(_ => null!))
            .AddPipeline(
                "null-eng-add",
                p => p
                    .UseStaging("s")
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector(_ => mimeMock)
                    .AddFileScanEngine(_ => null!)));

        using var nullSp = nullServices.BuildServiceProvider(validateScopes: true);
        foreach (var name in new[] { "null-http-use", "null-http-add", "null-eng-use", "null-eng-add" })
        {
            Action resolve = () => nullSp.GetRequiredKeyedService<UploadPipeline>(name);
            resolve.Should().ThrowExactly<InvalidOperationException>();
        }
    }

    [Fact]
    public async Task FileScanUploadScannerDetailedAndReferenceVerdictsCoverMapperBranchesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var mockClient = new Mock<IFileScanScannerClient>(MockBehavior.Strict);
        using var scanner = new FileScanUploadScanner(
            mockClient.Object,
            new FileScanUploadScannerOptions
            {
                MaximumFileBytes = 1024,
                StagedStoreName = "quarantine",
            });
        using var payload = new MemoryStream("hello"u8.ToArray());

        // Null ScanResponse -> Unavailable with error message.
        mockClient.Setup(c => c.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScanResponse)null!);
        var nullResp = await scanner.ScanDetailedAsync(payload, 5, ct);
        nullResp.Verdict.Should().Be(TransferScanVerdict.Unavailable);
        nullResp.ErrorMessage.Should().Contain("empty");

        // Unknown verdict enum value -> Unavailable.
        mockClient.Setup(c => c.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ScanResponse { Verdict = (FileScanVerdict)99, ScannedBytes = 5, DurationMilliseconds = 0 });
        (await scanner.ScanDetailedAsync(payload, 5, ct)).Verdict.Should().Be(TransferScanVerdict.Unavailable);

        // Clean with mismatched ScannedBytes + nested SubResults + finding with blank EngineName + progress callback.
        var nestedFinding = new ScanFinding(string.Empty, "Rule_1", "ns");
        var subEngine = new ScanEngineResult(
            "leaf-engine",
            FileScanVerdict.Incomplete,
            3,
            "2.0",
            "db-v9",
            [nestedFinding],
            Duration: TimeSpan.FromMilliseconds(5));
        var parentEngine = new ScanEngineResult(
            "composite",
            FileScanVerdict.Incomplete,
            3,
            null,
            null,
            [],
            Duration: TimeSpan.FromMilliseconds(5),
            SubResults: [subEngine]);

        mockClient.Setup(c => c.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new ScanResponse
                {
                    Verdict = FileScanVerdict.Clean,
                    ScannedBytes = 3,
                    DurationMilliseconds = 12,
                    Engines = [parentEngine],
                });

        var updates = new List<UploadScannerProgressUpdate>();
        var mismatch = await scanner.ScanDetailedAsync(
            payload,
            5,
            (u, _) =>
            {
                updates.Add(u);
                return ValueTask.CompletedTask;
            },
            ct);
        mismatch.Verdict.Should().Be(TransferScanVerdict.Incomplete);
        mismatch.ErrorMessage.Should().Contain("did not match expected length");
        mismatch.RulesOrDatabaseVersion.Should().Be("db-v9");
        mismatch.EffectiveFindings.Should().ContainSingle(f => f.EngineName == "leaf-engine");
        updates.Should().NotBeEmpty();

        // Reference scan: null response, Incomplete, Failed, mismatched length, mismatched version.
        mockClient.Setup(c => c.ScanReferenceAsync(It.IsAny<ScanReferenceRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ReferenceScanResult)null!);
        (await scanner.ScanReferenceDetailedAsync("q", "k", "v1", 5, ct)).Verdict.Should().Be(TransferScanVerdict.Unavailable);

        mockClient.Setup(c => c.ScanReferenceAsync(It.IsAny<ScanReferenceRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ReferenceScanResult { StoreName = "q", ObjectKey = "k", Verdict = FileScanVerdict.Incomplete, ScannedBytes = 5 });
        (await scanner.ScanReferenceDetailedAsync("q", "k", "v1", 5, ct)).Verdict.Should().Be(TransferScanVerdict.Incomplete);

        mockClient.Setup(c => c.ScanReferenceAsync(It.IsAny<ScanReferenceRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ReferenceScanResult { StoreName = "q", ObjectKey = "k", Verdict = FileScanVerdict.Failed, ScannedBytes = 5 });
        (await scanner.ScanReferenceDetailedAsync("q", "k", "v1", 5, ct)).Verdict.Should().Be(TransferScanVerdict.Unavailable);

        mockClient.Setup(c => c.ScanReferenceAsync(It.IsAny<ScanReferenceRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ReferenceScanResult { StoreName = "q", ObjectKey = "k", Verdict = FileScanVerdict.Clean, ScannedBytes = 4, ScannedVersion = "v1" });
        var refLenMismatch = await scanner.ScanReferenceDetailedAsync("q", "k", "v1", 5, ct);
        refLenMismatch.Verdict.Should().Be(TransferScanVerdict.Incomplete);
        refLenMismatch.ErrorMessage.Should().Contain("did not match expected length");

        mockClient.Setup(c => c.ScanReferenceAsync(It.IsAny<ScanReferenceRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ReferenceScanResult { StoreName = "q", ObjectKey = "k", Verdict = FileScanVerdict.Clean, ScannedBytes = 5, ScannedVersion = "v2" });
        var refVerMismatch = await scanner.ScanReferenceDetailedAsync("q", "k", "v1", 5, ct);
        refVerMismatch.Verdict.Should().Be(TransferScanVerdict.Incomplete);
        refVerMismatch.ErrorMessage.Should().Contain("did not match expected version");

        // Transport exception branches: InvalidDataException, HttpRequestException with inner InvalidDataException,
        // IOException with inner InvalidDataException, OperationCanceledException (non-caller), unexpected exception rethrow.
        mockClient.Setup(c => c.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidDataException("corrupt"));
        (await scanner.ScanDetailedAsync(payload, 5, ct)).Verdict.Should().Be(TransferScanVerdict.Incomplete);

        mockClient.Setup(c => c.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("wrapped", new InvalidDataException("inner"), HttpStatusCode.BadGateway));
        (await scanner.ScanDetailedAsync(payload, 5, ct)).Verdict.Should().Be(TransferScanVerdict.Incomplete);

        mockClient.Setup(c => c.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("io wrapped", new InvalidDataException("inner")));
        (await scanner.ScanDetailedAsync(payload, 5, ct)).Verdict.Should().Be(TransferScanVerdict.Incomplete);

        mockClient.Setup(c => c.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException("internal timeout"));
        (await scanner.ScanDetailedAsync(payload, 5, ct)).Verdict.Should().Be(TransferScanVerdict.Unavailable);

        mockClient.Setup(c => c.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new NotSupportedException("unexpected"));
        Func<Task> unexpectedAct = () => scanner.ScanDetailedAsync(payload, 5, ct);
        await unexpectedAct.Should().ThrowExactlyAsync<NotSupportedException>();
    }

    [Fact]
    public async Task FileScanEngineUploadScannerCoversNullResultBlankNameProgressAndExceptionsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var engine = new Mock<IScanEngine>(MockBehavior.Strict);
        engine.SetupGet(e => e.EngineName).Returns("   ");
        engine.SetupGet(e => e.MaximumFileBytes).Returns(1024);

        var scanner = new FileScanEngineUploadScanner(engine.Object);
        scanner.ScannerName.Should().Be("FileScan.Engine");

        using var payload = new MemoryStream("hello"u8.ToArray());

        // Null result -> Unavailable.
        engine.Setup(e => e.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScanEngineResult)null!);
        var nullRes = await scanner.ScanDetailedAsync(payload, 5, ct);
        nullRes.Verdict.Should().Be(TransferScanVerdict.Unavailable);
        nullRes.ErrorMessage.Should().Contain("null");

        // Unknown verdict enum + TimeSpan.Zero duration + blank EngineName + progress callback.
        engine.Setup(e => e.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ScanEngineResult(" ", (FileScanVerdict)99, 5, null, "rv1", [], Duration: TimeSpan.Zero));
        var updates = new List<UploadScannerProgressUpdate>();
        var unknownRes = await scanner.ScanDetailedAsync(
            payload,
            5,
            (u, _) =>
            {
                updates.Add(u);
                return ValueTask.CompletedTask;
            },
            ct);
        unknownRes.Verdict.Should().Be(TransferScanVerdict.Unavailable);
        unknownRes.ScannerName.Should().Be("FileScan.Engine");
        updates.Should().NotBeEmpty();

        // Clean with mismatched ScannedBytes -> Incomplete.
        engine.Setup(e => e.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ScanEngineResult("eng", FileScanVerdict.Clean, 2, null, null, [], Duration: TimeSpan.FromMilliseconds(1)));
        var mismatch = await scanner.ScanDetailedAsync(payload, 5, ct);
        mismatch.Verdict.Should().Be(TransferScanVerdict.Incomplete);
        mismatch.ErrorMessage.Should().Contain("did not match expected length");

        // FileScanPayloadTooLargeException and FileScanException.
        engine.Setup(e => e.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FileScanPayloadTooLargeException("too large"));
        (await scanner.ScanDetailedAsync(payload, 5, ct)).Verdict.Should().Be(TransferScanVerdict.Incomplete);

        engine.Setup(e => e.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FileScanException("engine failure"));
        (await scanner.ScanDetailedAsync(payload, 5, ct)).Verdict.Should().Be(TransferScanVerdict.Unavailable);
    }
}
