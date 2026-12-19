using System.Text;

namespace AdaskoTheBeAsT.FileTransfer.Test;

public sealed class ComponentProgressReportingTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "component-progress-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompositeMimeDetectorReportsEachDetectorIndividuallyAndPopulatesOutcomesAsync(bool parallel)
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "sample.txt");
        await File.WriteAllTextAsync(path, "hello world", ct);

        var detectors = new IUploadMimeDetector[]
        {
            new StubNamedMimeDetector(
                "libmagic",
                (_, _, _) => ValueTask.FromResult(
                    new UploadMimeDetectionResult("text/plain", ".txt", true))),
            new StubNamedMimeDetector(
                "file-signatures",
                (_, _, _) => ValueTask.FromResult(new UploadMimeDetectionResult(null))),
            new StubNamedMimeDetector(
                "managedcode-mimetypes",
                (_, _, _) => ValueTask.FromResult(
                    new UploadMimeDetectionResult("text/plain", ".txt", true))),
        };

        var composite = new CompositeUploadMimeDetector(
            detectors,
            new CompositeUploadMimeDetectorOptions
            {
                Strategy = UploadMimeDetectionStrategy.Consensus,
                ExecutionMode = parallel ? UploadExecutionMode.Parallel : UploadExecutionMode.Sequential,
            });

        var updates = new List<UploadMimeDetectorProgressUpdate>();
        await using var sourceStream = File.OpenRead(path);
        var result = await composite.DetectResultAsync(
            sourceStream,
            "sample.txt",
            (update, _) =>
            {
                updates.Add(update);
                return ValueTask.CompletedTask;
            },
            ct);

        result.MimeType.Should().Be("text/plain");
        result.Detectors.Should().HaveCount(3);
        result.Detectors!.Should().Contain(o => o.DetectorName == "libmagic" && o.Status == UploadMimeDetectorStatus.Completed);
        result.Detectors!.Should().Contain(o => o.DetectorName == "file-signatures" && o.Status == UploadMimeDetectorStatus.Completed && o.MimeType == null);
        result.Detectors!.Should().Contain(o => o.DetectorName == "managedcode-mimetypes" && o.Status == UploadMimeDetectorStatus.Completed);

        updates.Should().Contain(u => u.DetectorName == "libmagic" && u.Status == UploadMimeDetectorStatus.InProgress);
        updates.Should().Contain(u => u.DetectorName == "libmagic" && u.Status == UploadMimeDetectorStatus.Completed && u.MimeType == "text/plain");
        updates.Should().Contain(u => u.DetectorName == "file-signatures" && u.Status == UploadMimeDetectorStatus.Completed && u.MimeType == null);
        updates.Should().Contain(u => u.DetectorName == "managedcode-mimetypes" && u.Status == UploadMimeDetectorStatus.Completed);
    }

    [Fact]
    public async Task CompositeMimeDetectorFirstDetectedMarksRemainingDetectorsSkippedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var composite = new CompositeUploadMimeDetector(
            [
                new StubNamedMimeDetector(
                    "libmagic",
                    (_, _, _) => ValueTask.FromResult(new UploadMimeDetectionResult("text/plain", ".txt", true))),
                new StubNamedMimeDetector(
                    "file-signatures",
                    (_, _, _) => ValueTask.FromResult(new UploadMimeDetectionResult("text/plain", ".txt", true))),
            ],
            new CompositeUploadMimeDetectorOptions
            {
                Strategy = UploadMimeDetectionStrategy.FirstDetected,
                ExecutionMode = UploadExecutionMode.Sequential,
            });

        var updates = new List<UploadMimeDetectorProgressUpdate>();
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("hello"));
        var result = await composite.DetectResultAsync(
            stream,
            "sample.txt",
            (update, _) =>
            {
                updates.Add(update);
                return ValueTask.CompletedTask;
            },
            ct);

        result.MimeType.Should().Be("text/plain");
        result.Detectors!.Should().Contain(o => o.DetectorName == "file-signatures" && o.Status == UploadMimeDetectorStatus.Skipped);
        updates.Should().Contain(u => u.DetectorName == "file-signatures" && u.Status == UploadMimeDetectorStatus.Skipped);
    }

    [Fact]
    public async Task CompositeScannerReportsEachScannerIndividuallyAndMarksSkippedWhenShortCircuitedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var clam = new StubNamedDetailedScanner(
            "ClamAV",
            (_, len, _) => Task.FromResult(
                new UploadScanResult(
                    ScanVerdict.Infected,
                    "ClamAV",
                    len,
                    Findings: [new UploadScanFinding("ClamAV", "Eicar-Signature")],
                    Engines:
                    [
                        new UploadScanEngineOutcome(
                            "ClamAV",
                            ScanVerdict.Infected,
                            len,
                            RulesOrDatabaseVersion: "db-27500",
                            Findings: [new UploadScanFinding("ClamAV", "Eicar-Signature")],
                            Duration: TimeSpan.FromMilliseconds(14)),
                    ],
                    Duration: TimeSpan.FromMilliseconds(14))));
        var yara = new StubNamedDetailedScanner(
            "YARA-X",
            (_, len, _) => Task.FromResult(new UploadScanResult(ScanVerdict.Clean, "YARA-X", len)));

        var composite = new CompositeUploadScanner(
            [clam, yara],
            new CompositeUploadScannerOptions { ExecutionMode = UploadExecutionMode.Sequential });
        var updates = new List<UploadScannerProgressUpdate>();
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("test-bytes"));

        var result = await composite.ScanDetailedAsync(
            stream,
            stream.Length,
            (update, _) =>
            {
                updates.Add(update);
                return ValueTask.CompletedTask;
            },
            ct);

        result.Verdict.Should().Be(ScanVerdict.Infected);
        updates.Should().Contain(u => u.ScannerName == "ClamAV" && u.Status == UploadScannerStatus.InProgress);
        updates.Should().Contain(u =>
            u.ScannerName == "ClamAV"
            && u.Status == UploadScannerStatus.Completed
            && u.Verdict == ScanVerdict.Infected
            && u.Detail == "ClamAV:Eicar-Signature"
            && u.RulesOrDatabaseVersion == "db-27500");
        updates.Should().Contain(u => u.ScannerName == "YARA-X" && u.Status == UploadScannerStatus.Skipped);
    }

    [Fact]
    public async Task CompositeScannerParallelReportsAllScannersAndCapturesFailuresAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "payload.bin");
        var bytes = Encoding.UTF8.GetBytes("parallel scan payload");
        await File.WriteAllBytesAsync(path, bytes, ct);

        var clam = new StubNamedDetailedScanner(
            "ClamAV",
            (_, len, _) => Task.FromResult(
                new UploadScanResult(
                    ScanVerdict.Clean,
                    "ClamAV",
                    len,
                    RulesOrDatabaseVersion: "db-1",
                    Duration: TimeSpan.FromMilliseconds(9))));
        var yara = new StubNamedDetailedScanner(
            "YARA-X",
            (_, _, _) => throw new InvalidOperationException("YARA daemon unreachable"));

        var composite = new CompositeUploadScanner(
            [clam, yara],
            new CompositeUploadScannerOptions { ExecutionMode = UploadExecutionMode.Parallel });
        var updates = new List<UploadScannerProgressUpdate>();

        Func<Task> act = () => composite.ScanStagedFileDetailedAsync(
            new StagedScanFile("k1", path, "payload.bin", bytes.Length),
            (update, _) =>
            {
                updates.Add(update);
                return ValueTask.CompletedTask;
            },
            ct);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*YARA daemon unreachable*");
        updates.Should().Contain(u => u.ScannerName == "ClamAV" && u.Status == UploadScannerStatus.Completed && u.Verdict == ScanVerdict.Clean);
        updates.Should().Contain(u =>
            u.ScannerName == "YARA-X"
            && u.Status == UploadScannerStatus.Failed
            && u.Error != null
            && u.Error.Contains("YARA daemon unreachable", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UploadPipelineStreamsPerDetectorAndPerScannerProgressAndAttachesOutcomesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var staging = new UploadStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "staging") });
        var detector = new CompositeUploadMimeDetector(
            [
                new StubNamedMimeDetector(
                    "libmagic",
                    (_, _, _) => ValueTask.FromResult(
                        new UploadMimeDetectionResult("text/plain", ".txt", true))),
                new StubNamedMimeDetector(
                    "file-signatures",
                    (_, _, _) => ValueTask.FromResult(
                        new UploadMimeDetectionResult("text/plain", ".txt", true))),
            ],
            new CompositeUploadMimeDetectorOptions
            {
                Strategy = UploadMimeDetectionStrategy.Consensus,
                ExecutionMode = UploadExecutionMode.Parallel,
            });
        var scanner = new CompositeUploadScanner(
            [
                new StubNamedDetailedScanner(
                    "ClamAV",
                    (_, len, _) => Task.FromResult(new UploadScanResult(ScanVerdict.Clean, "ClamAV", len))),
                new StubNamedDetailedScanner(
                    "YARA-X",
                    (_, len, _) => Task.FromResult(new UploadScanResult(ScanVerdict.Clean, "YARA-X", len))),
            ],
            new CompositeUploadScannerOptions { ExecutionMode = UploadExecutionMode.Parallel });

        var pipeline = new UploadPipeline(
            staging,
            new UploadMimePolicy(detector, new UploadMimePolicyOptions { AllowedMimeTypes = ["text/plain"] }),
            scanner);
        var storage = new DirectoryUploadStorage(Path.Combine(_root, "final"));
        var progress = new RecordingComponentProgress();

        var result = await pipeline.RunAsync(
            ReceiveSingleFile("doc.txt", "pipeline test body"),
            storage,
            new UploadLimits { MaxFileBytes = 1024, MaxBatchBytes = 2048 },
            progress,
            ct);

        result.Files.Should().ContainSingle();
        result.Files[0].File.MimeDetectors.Should().HaveCount(2);
        progress.MimeDetectors.Should().Contain(p => p.FileNumber == 1 && p.DetectorName == "libmagic" && p.Status == UploadMimeDetectorStatus.Completed);
        progress.MimeDetectors.Should().Contain(p => p.FileNumber == 1 && p.DetectorName == "file-signatures" && p.Status == UploadMimeDetectorStatus.Completed);
        progress.Scanners.Should().Contain(p => p.FileNumber == 1 && p.ScannerName == "ClamAV" && p.Status == UploadScannerStatus.Completed && p.Verdict == ScanVerdict.Clean);
        progress.Scanners.Should().Contain(p => p.FileNumber == 1 && p.ScannerName == "YARA-X" && p.Status == UploadScannerStatus.Completed && p.Verdict == ScanVerdict.Clean);
    }

    [Fact]
    public async Task UploadPipelineAttachesMimeDetectorOutcomesToRejectedExceptionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var staging = new UploadStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "staging-rej") });
        var detector = new CompositeUploadMimeDetector(
            [
                new StubNamedMimeDetector(
                    "libmagic",
                    (_, _, _) => ValueTask.FromResult(
                        new UploadMimeDetectionResult("application/x-msdownload", ".exe", false))),
                new StubNamedMimeDetector(
                    "file-signatures",
                    (_, _, _) => ValueTask.FromResult(
                        new UploadMimeDetectionResult("application/x-msdownload", ".exe", false))),
            ],
            new CompositeUploadMimeDetectorOptions
            {
                Strategy = UploadMimeDetectionStrategy.Consensus,
                ExecutionMode = UploadExecutionMode.Sequential,
            });
        var scanner = new StubNamedDetailedScanner(
            "ClamAV",
            (_, len, _) => Task.FromResult(new UploadScanResult(ScanVerdict.Clean, "ClamAV", len)));

        var pipeline = new UploadPipeline(
            staging,
            new UploadMimePolicy(detector, new UploadMimePolicyOptions { AllowedMimeTypes = ["text/plain"] }),
            scanner);
        var storage = new DirectoryUploadStorage(Path.Combine(_root, "final-rej"));
        var progress = new RecordingComponentProgress();

        Func<Task> act = () => pipeline.RunAsync(
            ReceiveSingleFile("fake.txt", "MZ-not-text"),
            storage,
            new UploadLimits { MaxFileBytes = 1024, MaxBatchBytes = 2048 },
            progress,
            ct);

        var ex = (await act.Should().ThrowAsync<UploadRejectedException>()).Which;
        ex.Error.Should().Be(UploadError.MimeNotAllowed);
        ex.MimeDetectors.Should().HaveCount(2);
        progress.MimeDetectors.Should().Contain(p => p.DetectorName == "libmagic" && p.Status == UploadMimeDetectorStatus.Completed);
        progress.MimeDetectors.Should().Contain(p => p.DetectorName == "file-signatures" && p.Status == UploadMimeDetectorStatus.Completed);
    }

    private static Func<UploadWorkspace, CancellationToken, Task<IReadOnlyList<UploadField>>> ReceiveSingleFile(
        string fileName,
        string content) =>
        async (workspace, token) =>
        {
            var (_, output) = workspace.CreateFile(new IncomingUpload("files", fileName));
            await using (output)
            {
                await output.WriteAsync(Encoding.UTF8.GetBytes(content), token);
            }

            return [];
        };
}
