using System.Text;

namespace AdaskoTheBeAsT.FileTransfer.Test;

public sealed class DetailedUploadScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ft-detailed-{Guid.NewGuid():N}");

    public DetailedUploadScannerTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task UploadPipeline_AttachesUploadScanResultOnCleanUploadAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var payload = Encoding.UTF8.GetBytes("clean detailed payload");
        var staging = new UploadStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "staging-clean") });
        var mimePolicy = new UploadMimePolicy(
            new FixedMimeDetector("text/plain"),
            new UploadMimePolicyOptions { AllowedMimeTypes = ["text/plain"] });
        var expectedResult = new UploadScanResult(
            ScanVerdict.Clean,
            "composite",
            payload.Length,
            Engines:
            [
                new UploadScanEngineOutcome("yarax", ScanVerdict.Clean, payload.Length, "1.1.0", "rules-2026"),
                new UploadScanEngineOutcome("clamav", ScanVerdict.Clean, payload.Length, "1.4", "27500"),
            ],
            RulesOrDatabaseVersion: "rules-2026",
            Duration: TimeSpan.FromMilliseconds(12));
        var scanner = new StubDetailedStagedScanner(expectedResult);
        var pipeline = new UploadPipeline(staging, mimePolicy, scanner);
        var storage = new MemoryUploadStorage();

        var batch = await pipeline.RunAsync(
            async (
                workspace,
                token) =>
            {
                var (_, writer) = workspace.CreateFile(new IncomingUpload("file", "clean.txt"));
                await using (writer.ConfigureAwait(false))
                {
                    await writer.WriteAsync(payload, token).ConfigureAwait(false);
                }

                return [];
            },
            storage,
            new UploadLimits
            {
                MaxFileBytes = 1024 * 1024,
                MaxBatchBytes = 1024 * 1024
            },
            cancellationToken: ct);

        batch.Files.Should().ContainSingle();
        batch.Files[0].File.ScanResult.Should().Be(expectedResult);
        batch.Files[0].File.ScanResult!.FormatSummary().Should().Contain("yarax=Clean (rules-2026)");
        scanner.StagedDetailedCalls.Should().Be(1);
        scanner.StreamDetailedCalls.Should().Be(0);
    }

    [Fact]
    public async Task UploadPipeline_AttachesFindingsToUploadRejectedExceptionOnInfectedUploadAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var payload = Encoding.UTF8.GetBytes("bad detailed payload");
        var staging = new UploadStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "staging-bad") });
        var mimePolicy = new UploadMimePolicy(
            new FixedMimeDetector("text/plain"),
            new UploadMimePolicyOptions { AllowedMimeTypes = ["text/plain"] });
        var finding = new UploadScanFinding("yarax", "Rule_SuspiciousMacro", "corp", ["malware"]);
        var infectedResult = new UploadScanResult(
            ScanVerdict.Infected,
            "yarax",
            payload.Length,
            Findings: [finding],
            Engines: [new UploadScanEngineOutcome("yarax", ScanVerdict.Infected, payload.Length, Findings: [finding])]);
        var scanner = new StubDetailedStreamScanner(infectedResult);
        var pipeline = new UploadPipeline(staging, mimePolicy, scanner);
        var storage = new MemoryUploadStorage();

        Func<Task> act = () => pipeline.RunAsync(
            async (
                workspace,
                token) =>
            {
                var (_, writer) = workspace.CreateFile(new IncomingUpload("file", "bad.txt"));
                await using (writer.ConfigureAwait(false))
                {
                    await writer.WriteAsync(payload, token).ConfigureAwait(false);
                }

                return [];
            },
            storage,
            new UploadLimits
            {
                MaxFileBytes = 1024 * 1024,
                MaxBatchBytes = 1024 * 1024
            },
            cancellationToken: ct);

        var assertion = await act.Should().ThrowAsync<UploadRejectedException>();
        assertion.Which.Error.Should().Be(UploadError.Malware);
        assertion.Which.ScanResult.Should().Be(infectedResult);
        assertion.Which.ScanResult!.EffectiveFindings.Should()
            .ContainSingle(f => f.Identifier == "Rule_SuspiciousMacro");
        assertion.Which.ScanResult!.FormatSummary().Should().Be("yarax:Rule_SuspiciousMacro");
    }

    [Fact]
    public async Task CompositeUploadScanner_AggregatesDetailedFindingsAndSyntheticOutcomesInParallelAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var payload = "composite detailed stream"u8.ToArray();
        using var stream = new MemoryStream(payload);

        var detailedFinding = new UploadScanFinding("clamav", "Win.Test.Marker");
        var detailedScanner = new StubDetailedStreamScanner(
            new UploadScanResult(
                ScanVerdict.Infected,
                "clamav",
                payload.Length,
                Findings: [detailedFinding],
                Engines:
                [
                    new UploadScanEngineOutcome(
                        "clamav",
                        ScanVerdict.Infected,
                        payload.Length,
                        Findings: [detailedFinding])
                ]));
        var plainScanner = new PlainCleanScanner();

        var composite = new CompositeUploadScanner(
            [plainScanner, detailedScanner],
            new CompositeUploadScannerOptions { ExecutionMode = UploadExecutionMode.Parallel });

        var result = await composite.ScanDetailedAsync(stream, payload.Length, ct);

        result.Verdict.Should().Be(ScanVerdict.Infected);
        result.ScannerName.Should().Be("composite");
        result.EffectiveFindings.Should()
            .ContainSingle(f => f.EngineName == "clamav" && f.Identifier == "Win.Test.Marker");
        result.EffectiveEngines.Should().Contain(e => e.EngineName == "clamav" && e.Verdict == ScanVerdict.Infected);
    }

    private sealed class FixedMimeDetector(string mimeType) : IUploadMimeDetector
    {
        public ValueTask<string?> DetectAsync(
            Stream source,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<string?>(mimeType);
    }

    private sealed class StubDetailedStagedScanner(UploadScanResult result)
        : IStagedUploadScanner, IDetailedUploadScanner
    {
        public long MaximumFileBytes => 10 * 1024 * 1024;
        public int StagedDetailedCalls { get; private set; }
        public int StreamDetailedCalls { get; private set; }

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(result.Verdict);

        public Task<ScanVerdict> ScanStagedFileAsync(
            StagedScanFile file,
            CancellationToken cancellationToken) =>
            Task.FromResult(result.Verdict);

        public Task<UploadScanResult> ScanDetailedAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken)
        {
            StreamDetailedCalls++;
            return Task.FromResult(result);
        }

        public Task<UploadScanResult> ScanStagedFileDetailedAsync(
            StagedScanFile file,
            CancellationToken cancellationToken)
        {
            StagedDetailedCalls++;
            return Task.FromResult(result);
        }
    }

    private sealed class StubDetailedStreamScanner(UploadScanResult result) : IDetailedUploadScanner
    {
        public long MaximumFileBytes => 10 * 1024 * 1024;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(result.Verdict);

        public Task<UploadScanResult> ScanDetailedAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(result);
    }

    private sealed class PlainCleanScanner : IUploadScanner
    {
        public long MaximumFileBytes => 10 * 1024 * 1024;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(ScanVerdict.Clean);
    }

    private sealed class MemoryUploadStorage : IUploadStorage
    {
        public Task<StorageReceipt> StoreAsync(
            ValidatedUpload file,
            Stream source,
            CancellationToken cancellationToken) =>
            Task.FromResult(new StorageReceipt(file.Key, "v1"));

        public Task DeleteAsync(
            StorageReceipt receipt,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
