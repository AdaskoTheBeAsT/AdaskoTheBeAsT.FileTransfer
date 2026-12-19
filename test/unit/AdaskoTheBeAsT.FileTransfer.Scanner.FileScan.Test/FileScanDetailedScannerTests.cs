using AdaskoTheBeAsT.FileScan.Abstractions;
using AdaskoTheBeAsT.FileScan.Client.Http;
using AdaskoTheBeAsT.FileScan.Contracts;
using Moq;
using FileScanVerdict = AdaskoTheBeAsT.FileScan.Contracts.ScanVerdict;
using TransferScanVerdict = AdaskoTheBeAsT.FileTransfer.ScanVerdict;

namespace AdaskoTheBeAsT.FileTransfer.Scanner.FileScan.Test;

public sealed class FileScanDetailedScannerTests
{
    [Fact]
    public async Task FileScanEngineUploadScanner_FlattensCompositeSubResultsAndFindingsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var engine = new Mock<IScanEngine>(MockBehavior.Strict);
        engine.SetupGet(e => e.MaximumFileBytes).Returns(1024 * 1024);

        var yaraFinding = new ScanFinding(
            "yarax",
            "Suspicious_Rule",
            "security",
            ["trojan"],
            new Dictionary<string, string>(StringComparer.Ordinal) { ["severity"] = "high" });
        var compositeResult = new ScanEngineResult(
            EngineName: "composite",
            Verdict: FileScanVerdict.Infected,
            ScannedBytes: 5,
            EngineVersion: null,
            RulesOrDatabaseVersion: null,
            Findings: [yaraFinding],
            Duration: TimeSpan.FromMilliseconds(25),
            SubResults:
            [
                new ScanEngineResult(
                    "clamav",
                    FileScanVerdict.Clean,
                    5,
                    "1.4",
                    "27500",
                    [],
                    Duration: TimeSpan.FromMilliseconds(10)),
                new ScanEngineResult(
                    "yarax",
                    FileScanVerdict.Infected,
                    5,
                    "1.25",
                    "rules-v3",
                    [yaraFinding],
                    Duration: TimeSpan.FromMilliseconds(15)),
            ]);

        engine
            .Setup(e => e.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(compositeResult);

        var scanner = new FileScanEngineUploadScanner(engine.Object);
        using var stream = new MemoryStream("hello"u8.ToArray());

        var detailed = await scanner.ScanDetailedAsync(stream, 5, ct);

        detailed.Verdict.Should().Be(TransferScanVerdict.Infected);
        detailed.ScannerName.Should().Be("composite");
        detailed.ScannedBytes.Should().Be(5);
        detailed.Duration.Should().Be(TimeSpan.FromMilliseconds(25));
        detailed.EffectiveEngines.Should().HaveCount(2);
        detailed.EffectiveEngines.Should().Contain(e =>
            e.EngineName == "clamav" && e.Verdict == TransferScanVerdict.Clean && e.RulesOrDatabaseVersion == "27500");
        detailed.EffectiveEngines.Should().Contain(e =>
            e.EngineName == "yarax" && e.Verdict == TransferScanVerdict.Infected &&
            e.RulesOrDatabaseVersion == "rules-v3");
        detailed.EffectiveFindings.Should().ContainSingle(f =>
            f.EngineName == "yarax"
            && f.Identifier == "Suspicious_Rule"
            && f.Namespace == "security"
            && f.Metadata!["severity"] == "high");
        detailed.FormatSummary().Should().Be("yarax:Suspicious_Rule");
    }

    [Fact]
    public async Task FileScanUploadScanner_MapsReferenceDetailedResultAndToctouMismatchErrorMessageAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = new Mock<IFileScanScannerClient>(MockBehavior.Strict);
        client
            .Setup(c => c.ScanReferenceAsync(It.IsAny<ScanReferenceRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new ReferenceScanResult
                {
                    StoreName = "quarantine",
                    ObjectKey = "obj-1",
                    ScannedVersion = "v2",
                    ScannedBytes = 10,
                    Verdict = FileScanVerdict.Clean,
                    Engines =
                    [
                        new ScanEngineResult("yarax", FileScanVerdict.Clean, 10, "1.25", "rules-v4", []),
                    ],
                });

        var scanner = new FileScanUploadScanner(
            client.Object,
            new FileScanUploadScannerOptions { MaximumFileBytes = 1024 });

        var mismatched = await scanner.ScanReferenceDetailedAsync(
            "quarantine",
            "obj-1",
            expectedVersion: "v1",
            expectedLength: 10,
            cancellationToken: ct);

        mismatched.Verdict.Should().Be(TransferScanVerdict.Incomplete);
        mismatched.ErrorMessage.Should().Contain("v2").And.Contain("v1");
        mismatched.EffectiveEngines.Should()
            .ContainSingle(e => e.EngineName == "yarax" && e.RulesOrDatabaseVersion == "rules-v4");

        var matched = await scanner.ScanReferenceDetailedAsync(
            "quarantine",
            "obj-1",
            expectedVersion: "v2",
            expectedLength: 10,
            cancellationToken: ct);

        matched.Verdict.Should().Be(TransferScanVerdict.Clean);
        matched.ErrorMessage.Should().BeNull();
    }

    [Fact]
    public async Task FileScanEngineUploadScanner_ReportsPerSubEngineProgressAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var engine = new Mock<IScanEngine>(MockBehavior.Strict);
        engine.SetupGet(e => e.EngineName).Returns("composite");
        engine.SetupGet(e => e.MaximumFileBytes).Returns(1024 * 1024);

        var finding = new ScanFinding("yarax", "Rule_Match");
        engine
            .Setup(e => e.ScanStreamAsync(It.IsAny<Stream>(), 5, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new ScanEngineResult(
                    "composite",
                    FileScanVerdict.Infected,
                    5,
                    null,
                    null,
                    [finding],
                    Duration: TimeSpan.FromMilliseconds(22),
                    SubResults:
                    [
                        new ScanEngineResult("clamav", FileScanVerdict.Clean, 5, "1.4", "27500", [], Duration: TimeSpan.FromMilliseconds(9)),
                        new ScanEngineResult("yarax", FileScanVerdict.Infected, 5, "1.0", "rules-v3", [finding], Duration: TimeSpan.FromMilliseconds(13)),
                    ]));

        var scanner = new FileScanEngineUploadScanner(engine.Object);
        var updates = new List<UploadScannerProgressUpdate>();
        using var stream = new MemoryStream("hello"u8.ToArray());

        var result = await scanner.ScanDetailedAsync(
            stream,
            5,
            (update, _) =>
            {
                updates.Add(update);
                return ValueTask.CompletedTask;
            },
            ct);

        result.Verdict.Should().Be(TransferScanVerdict.Infected);
        updates.Should().Contain(u => u.ScannerName == "composite" && u.Status == UploadScannerStatus.InProgress);
        updates.Should().Contain(u =>
            u.ScannerName == "clamav"
            && u.Status == UploadScannerStatus.Completed
            && u.Verdict == TransferScanVerdict.Clean
            && u.RulesOrDatabaseVersion == "27500");
        updates.Should().Contain(u =>
            u.ScannerName == "yarax"
            && u.Status == UploadScannerStatus.Completed
            && u.Verdict == TransferScanVerdict.Infected
            && u.Detail == "yarax:Rule_Match"
            && u.RulesOrDatabaseVersion == "rules-v3");
    }
}
