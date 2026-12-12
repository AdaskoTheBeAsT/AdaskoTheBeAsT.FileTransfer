using System.Text;

namespace AdaskoTheBeAsT.FileTransfer.Test;

public sealed class CompositeAndExtensionDetectionTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "uploads-composite-" + Guid.NewGuid().ToString("N"));

    private static readonly UploadLimits Limits = new()
    {
        MaxFileBytes = 1024 * 1024,
        MaxBatchBytes = 2 * 1024 * 1024
    };

    [Theory]
    [InlineData("PNG", ".png")]
    [InlineData(".PDF", ".pdf")]
    [InlineData("  .jpg ", ".jpg")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(".", null)]
    [InlineData("../exe", null)]
    [InlineData(".a/b", null)]
    public void NormalizesExtensionsSafely(
        string input,
        string? expected)
    {
        UploadMimeExtensionMap.NormalizeExtension(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("report.PDF", ".pdf")]
    [InlineData("../nested/photo.JPEG", ".jpeg")]
    [InlineData(@"C:\dir\archive.tar.gz", ".gz")]
    [InlineData(".env", null)]
    [InlineData("README", null)]
    [InlineData("trailing.", null)]
    [InlineData(null, null)]
    public void ExtractsExtensionsSafelyFromUntrustedFileNames(
        string? fileName,
        string? expected)
    {
        UploadMimeExtensionMap.ExtractExtension(fileName).Should().Be(expected);
    }

    [Fact]
    public void CreateResultReturnsMimeCanonicalExtensionAndMatchFlag()
    {
        var jpegMatch = UploadMimeExtensionMap.CreateResult("image/jpeg", "photo.jpeg");
        jpegMatch.MimeType.Should().Be("image/jpeg");
        jpegMatch.Extension.Should().Be(".jpg");
        jpegMatch.ExtensionMatchesMimeType.Should().BeTrue();

        var mismatch = UploadMimeExtensionMap.CreateResult("image/png", "spoofed.pdf");
        mismatch.MimeType.Should().Be("image/png");
        mismatch.Extension.Should().Be(".png");
        mismatch.ExtensionMatchesMimeType.Should().BeFalse();

        var missingExt = UploadMimeExtensionMap.CreateResult("image/png", "noextension");
        missingExt.MimeType.Should().Be("image/png");
        missingExt.Extension.Should().Be(".png");
        missingExt.ExtensionMatchesMimeType.Should().BeFalse();

        var noFileName = UploadMimeExtensionMap.CreateResult("image/png");
        noFileName.MimeType.Should().Be("image/png");
        noFileName.Extension.Should().Be(".png");
        noFileName.ExtensionMatchesMimeType.Should().BeNull();

        var undetected = UploadMimeExtensionMap.CreateResult(null, "note.txt");
        undetected.MimeType.Should().BeNull();
        undetected.Extension.Should().BeNull();
        undetected.ExtensionMatchesMimeType.Should().BeFalse();
    }

    [Fact]
    public async Task PipelinePopulatesThreeFieldMimeResultAndEnforcesRequireExtensionMatch()
    {
        var stagingDir = Path.Combine(_root, "staging");
        var finalDir = Path.Combine(_root, "final");
        var detector = new ConstantResultDetector("image/png", ".png");
        var scanner = new ConstantScanner(ScanVerdict.Clean, 4096);
        var token = TestContext.Current.CancellationToken;

        // Default RequireExtensionMatch = false reports mismatch without rejecting.
        var permissive = new UploadPipeline(
            new UploadStaging(new() { Directory = stagingDir }),
            new UploadMimePolicy(detector, new() { AllowedMimeTypes = ["image/png"] }),
            scanner);
        var storage = new DirectoryUploadStorage(finalDir);

        var mismatchedOk = await permissive.RunAsync(
            Receive("spoofed.pdf", "fake-png"),
            storage,
            Limits,
            cancellationToken: token);
        var validated = mismatchedOk.Files.Should().ContainSingle().Which.File;
        validated.MimeType.Should().Be("image/png");
        validated.Extension.Should().Be(".png");
        validated.ExtensionMatchesMimeType.Should().BeFalse();

        // RequireExtensionMatch = true rejects mismatched or missing extensions and allows matching ones.
        var strict = new UploadPipeline(
            new UploadStaging(new() { Directory = stagingDir }),
            new UploadMimePolicy(
                detector,
                new()
                {
                    AllowedMimeTypes = ["image/png"],
                    RequireExtensionMatch = true
                }),
            scanner);

        Func<Task> mismatchedReject = () => strict.RunAsync(
            Receive("spoofed.pdf", "fake-png"),
            storage,
            Limits,
            cancellationToken: token);
        (await mismatchedReject.Should().ThrowExactlyAsync<UploadRejectedException>())
            .Which.Error.Should().Be(UploadError.MimeNotAllowed);

        Func<Task> missingExtReject = () => strict.RunAsync(
            Receive("noextension", "fake-png"),
            storage,
            Limits,
            cancellationToken: token);
        (await missingExtReject.Should().ThrowExactlyAsync<UploadRejectedException>())
            .Which.Error.Should().Be(UploadError.MimeNotAllowed);

        var matchedOk = await strict.RunAsync(
            Receive("valid.PNG", "fake-png"),
            storage,
            Limits,
            cancellationToken: token);
        var strictFile = matchedOk.Files.Should().ContainSingle().Which.File;
        strictFile.MimeType.Should().Be("image/png");
        strictFile.Extension.Should().Be(".png");
        strictFile.ExtensionMatchesMimeType.Should().BeTrue();
    }

    [Theory]
    [InlineData(UploadExecutionMode.Sequential)]
    [InlineData(UploadExecutionMode.Parallel)]
    public async Task CompositeMimeDetectorAppliesUnanimousConsensusAndFirstDetectedStrategies(UploadExecutionMode mode)
    {
        var token = TestContext.Current.CancellationToken;
        using var stream = new MemoryStream("payload"u8.ToArray());

        // Unanimous: both agree (case-insensitive) -> succeeds with 3 fields.
        var unanimousOk = new CompositeUploadMimeDetector(
            [new ConstantResultDetector("image/png", ".png"), new ConstantResultDetector("IMAGE/PNG", "png")],
            new CompositeUploadMimeDetectorOptions
            {
                ExecutionMode = mode,
                Strategy = UploadMimeDetectionStrategy.Unanimous
            });
        var res1 = await unanimousOk.DetectResultAsync(stream, "pic.png", token);
        res1.MimeType.Should().Be("image/png");
        res1.Extension.Should().Be(".png");
        res1.ExtensionMatchesMimeType.Should().BeTrue();
        stream.Position.Should().Be(0);

        // Unanimous: one returns null -> fails closed.
        var unanimousNull = new CompositeUploadMimeDetector(
            [new ConstantResultDetector("image/png", ".png"), new ConstantResultDetector(null, null)],
            new CompositeUploadMimeDetectorOptions
            {
                ExecutionMode = mode,
                Strategy = UploadMimeDetectionStrategy.Unanimous
            });
        var res2 = await unanimousNull.DetectResultAsync(stream, "pic.png", token);
        res2.MimeType.Should().BeNull();
        res2.Extension.Should().BeNull();
        res2.ExtensionMatchesMimeType.Should().BeFalse();

        // Consensus: one abstains (null), other detects -> succeeds.
        var consensusAbstain = new CompositeUploadMimeDetector(
            [new ConstantResultDetector(null, null), new ConstantResultDetector("application/pdf", ".pdf")],
            new CompositeUploadMimeDetectorOptions
            {
                ExecutionMode = mode,
                Strategy = UploadMimeDetectionStrategy.Consensus
            });
        var res3 = await consensusAbstain.DetectResultAsync(stream, "doc.pdf", token);
        res3.MimeType.Should().Be("application/pdf");
        res3.Extension.Should().Be(".pdf");
        res3.ExtensionMatchesMimeType.Should().BeTrue();

        // Consensus: disagreement -> fails closed.
        var consensusConflict = new CompositeUploadMimeDetector(
            [new ConstantResultDetector("image/png", ".png"), new ConstantResultDetector("application/pdf", ".pdf")],
            new CompositeUploadMimeDetectorOptions
            {
                ExecutionMode = mode,
                Strategy = UploadMimeDetectionStrategy.Consensus
            });
        (await consensusConflict.DetectResultAsync(stream, "pic.png", token)).MimeType.Should().BeNull();

        // FirstDetected: picks first non-null in registration order even in parallel mode.
        var firstDetected = new CompositeUploadMimeDetector(
            [
                new ConstantResultDetector(null, null), new ConstantResultDetector("application/pdf", ".pdf"),
                new ConstantResultDetector("image/png", ".png")
            ],
            new CompositeUploadMimeDetectorOptions
            {
                ExecutionMode = mode,
                Strategy = UploadMimeDetectionStrategy.FirstDetected
            });
        var res4 = await firstDetected.DetectResultAsync(stream, "doc.pdf", token);
        res4.MimeType.Should().Be("application/pdf");
        res4.Extension.Should().Be(".pdf");
        res4.ExtensionMatchesMimeType.Should().BeTrue();
    }

    [Theory]
    [InlineData(UploadExecutionMode.Sequential)]
    [InlineData(UploadExecutionMode.Parallel)]
    public async Task CompositeMimeDetectorHandlesNonSeekableStreams(UploadExecutionMode mode)
    {
        using var nonSeekable = new NonSeekableMemoryStream("hello-world"u8.ToArray());
        var d1 = new ReadingDetector("text/plain");
        var d2 = new ReadingDetector("text/plain");
        var composite = new CompositeUploadMimeDetector(
            [d1, d2],
            new CompositeUploadMimeDetectorOptions
            {
                ExecutionMode = mode,
                Strategy = UploadMimeDetectionStrategy.Unanimous
            });

        var result = await composite.DetectResultAsync(nonSeekable, "note.txt", TestContext.Current.CancellationToken);

        result.MimeType.Should().Be("text/plain");
        result.Extension.Should().Be(".txt");
        result.ExtensionMatchesMimeType.Should().BeTrue();
        d1.ReadBytes.Should().Be("hello-world");
        d2.ReadBytes.Should().Be("hello-world");
    }

    [Fact]
    public async Task CompositeMimeDetectorRunsConcurrentlyOnRealFileStreamAndMemoryStream()
    {
        Directory.CreateDirectory(_root);
        var filePath = Path.Combine(_root, "sample.bin");
        var expected = Encoding.UTF8.GetBytes(new string('A', 4096) + "TAIL");
        await File.WriteAllBytesAsync(filePath, expected, TestContext.Current.CancellationToken);

        foreach (var useFileStream in new[] { false, true })
        {
            using var barrier = new CountdownEvent(2);
            var d1 = new BarrierDetector(barrier, "application/pdf");
            var d2 = new BarrierDetector(barrier, "application/pdf");
            var composite = new CompositeUploadMimeDetector(
                [d1, d2],
                new CompositeUploadMimeDetectorOptions { ExecutionMode = UploadExecutionMode.Parallel });

            await using Stream source = useFileStream
                ? new FileStream(
                    filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    4096,
                    FileOptions.Asynchronous)
                : new MemoryStream(expected, writable: false);

            var result = await composite.DetectResultAsync(source, "report.pdf", TestContext.Current.CancellationToken);

            result.MimeType.Should().Be("application/pdf");
            result.Extension.Should().Be(".pdf");
            result.ExtensionMatchesMimeType.Should().BeTrue();
            d1.BytesRead.Should().Equal(expected);
            d2.BytesRead.Should().Equal(expected);
            source.Position.Should().Be(0);
        }
    }

    [Theory]
    [InlineData(UploadExecutionMode.Sequential)]
    [InlineData(UploadExecutionMode.Parallel)]
    public async Task CompositeScannerRequiresAllCleanAndUsesMinimumMaximumFileBytes(UploadExecutionMode mode)
    {
        var token = TestContext.Current.CancellationToken;
        using var stream = new MemoryStream("payload"u8.ToArray());

        var cleanComposite = new CompositeUploadScanner(
            [new ConstantScanner(ScanVerdict.Clean, 4096), new ConstantScanner(ScanVerdict.Clean, 1024)],
            new CompositeUploadScannerOptions { ExecutionMode = mode });
        cleanComposite.MaximumFileBytes.Should().Be(1024);
        (await cleanComposite.ScanAsync(stream, stream.Length, token)).Should().Be(ScanVerdict.Clean);
        (await cleanComposite.ScanAsync(stream, 1025, token)).Should().Be(ScanVerdict.Incomplete);

        var infectedComposite = new CompositeUploadScanner(
            [new ConstantScanner(ScanVerdict.Clean, 4096), new ConstantScanner(ScanVerdict.Infected, 2048)],
            new CompositeUploadScannerOptions { ExecutionMode = mode });
        (await infectedComposite.ScanAsync(stream, stream.Length, token)).Should().Be(ScanVerdict.Infected);

        var unavailableComposite = new CompositeUploadScanner(
            [new ConstantScanner(ScanVerdict.Clean, 4096), new ConstantScanner(ScanVerdict.Unavailable, 2048)],
            new CompositeUploadScannerOptions { ExecutionMode = mode });
        (await unavailableComposite.ScanAsync(stream, stream.Length, token)).Should().Be(ScanVerdict.Unavailable);
    }

    [Fact]
    public async Task CompositeScannerParallelModeExecutesConcurrentlyOnRealFileStreamAndRespectsVerdictPrecedence()
    {
        Directory.CreateDirectory(_root);
        var filePath = Path.Combine(_root, "scan-target.bin");
        var payload = new byte[128 * 1024];
        Random.Shared.NextBytes(payload);
        await File.WriteAllBytesAsync(filePath, payload, TestContext.Current.CancellationToken);

        using var barrier = new CountdownEvent(2);
        var s1 = new BarrierScanner(barrier, ScanVerdict.Clean, 1024 * 1024);
        var s2 = new BarrierScanner(barrier, ScanVerdict.Clean, 512 * 1024);
        var parallelClean = new CompositeUploadScanner(
            [s1, s2],
            new CompositeUploadScannerOptions { ExecutionMode = UploadExecutionMode.Parallel });

        await using (var fs = new FileStream(
                         filePath,
                         FileMode.Open,
                         FileAccess.Read,
                         FileShare.Read,
                         4096,
                         FileOptions.Asynchronous))
        {
            var verdict = await parallelClean.ScanAsync(fs, fs.Length, TestContext.Current.CancellationToken);
            verdict.Should().Be(ScanVerdict.Clean);
            fs.Position.Should().Be(0);
        }

        s1.SeenBytes.Should().Equal(payload);
        s2.SeenBytes.Should().Equal(payload);

        // Precedence when CancelOnFirstNonClean = false: Infected beats Unavailable/Incomplete.
        using var mem = new MemoryStream(payload, writable: false);
        var precedence = new CompositeUploadScanner(
            [
                new ConstantScanner(ScanVerdict.Unavailable, 1024 * 1024),
                new DelayedScanner(TimeSpan.FromMilliseconds(40), ScanVerdict.Infected, 1024 * 1024),
            ],
            new CompositeUploadScannerOptions
            {
                ExecutionMode = UploadExecutionMode.Parallel,
                CancelOnFirstNonClean = false
            });
        (await precedence.ScanAsync(mem, mem.Length, TestContext.Current.CancellationToken)).Should()
            .Be(ScanVerdict.Infected);

        // Short-circuit: Infected immediately cancels a slow sibling scanner.
        var siblingCanceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shortCircuit = new CompositeUploadScanner(
            [
                new ConstantScanner(ScanVerdict.Infected, 1024 * 1024),
                new WaitingScanner(siblingCanceled, 1024 * 1024),
            ],
            new CompositeUploadScannerOptions { ExecutionMode = UploadExecutionMode.Parallel });
        (await shortCircuit.ScanAsync(mem, mem.Length, TestContext.Current.CancellationToken)).Should()
            .Be(ScanVerdict.Infected);
        (await siblingCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).Should()
            .BeTrue();
    }

    private static Func<UploadWorkspace, CancellationToken, Task<IReadOnlyList<UploadField>>> Receive(
        string fileName,
        string body) =>
        async (
            workspace,
            token) =>
        {
            var (_, output) = workspace.CreateFile(new IncomingUpload("files", fileName));
            await using (output)
            {
                await output.WriteAsync(Encoding.UTF8.GetBytes(body), token);
            }

            return [];
        };

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class ConstantResultDetector(
        string? mimeType,
        string? preferredExtension) : IUploadMimeDetector
    {
        public ValueTask<string?> DetectAsync(
            Stream source,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(mimeType);

        public ValueTask<UploadMimeDetectionResult> DetectResultAsync(
            Stream source,
            string? fileName = null,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(UploadMimeExtensionMap.CreateResult(mimeType, fileName, preferredExtension));
    }

    private sealed class ReadingDetector(string mimeType) : IUploadMimeDetector
    {
        public string ReadBytes { get; private set; } = string.Empty;

        public async ValueTask<string?> DetectAsync(
            Stream source,
            CancellationToken cancellationToken)
        {
            using var reader = new StreamReader(source, Encoding.UTF8, leaveOpen: true);
            ReadBytes = await reader.ReadToEndAsync(cancellationToken);
            return mimeType;
        }
    }

    private sealed class BarrierDetector(
        CountdownEvent barrier,
        string mimeType) : IUploadMimeDetector
    {
        public byte[] BytesRead { get; private set; } = [];

        public async ValueTask<string?> DetectAsync(
            Stream source,
            CancellationToken cancellationToken)
        {
            barrier.Signal();
            barrier.Wait(TimeSpan.FromSeconds(5), cancellationToken).Should().BeTrue("detectors must run concurrently");
            using var copy = new MemoryStream();
            await source.CopyToAsync(copy, cancellationToken);
            BytesRead = copy.ToArray();
            return mimeType;
        }
    }

    private sealed class ConstantScanner(
        ScanVerdict verdict,
        long maximum) : IUploadScanner
    {
        public long MaximumFileBytes => maximum;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(verdict);
    }

    private sealed class DelayedScanner(
        TimeSpan delay,
        ScanVerdict verdict,
        long maximum) : IUploadScanner
    {
        public long MaximumFileBytes => maximum;

        public async Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken)
        {
            await Task.Delay(delay, cancellationToken);
            return verdict;
        }
    }

    private sealed class WaitingScanner(
        TaskCompletionSource<bool> canceledSignal,
        long maximum) : IUploadScanner
    {
        public long MaximumFileBytes => maximum;

        public async Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
                canceledSignal.TrySetResult(false);
                return ScanVerdict.Clean;
            }
            catch (OperationCanceledException)
            {
                canceledSignal.TrySetResult(true);
                throw;
            }
        }
    }

    private sealed class BarrierScanner(
        CountdownEvent barrier,
        ScanVerdict verdict,
        long maximum) : IUploadScanner
    {
        public long MaximumFileBytes => maximum;
        public byte[] SeenBytes { get; private set; } = [];

        public async Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken)
        {
            barrier.Signal();
            barrier.Wait(TimeSpan.FromSeconds(5), cancellationToken).Should().BeTrue("scanners must run concurrently");
            using var copy = new MemoryStream();
            await source.CopyToAsync(copy, cancellationToken);
            SeenBytes = copy.ToArray();
            return verdict;
        }
    }

    private sealed class NonSeekableMemoryStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override long Seek(
            long offset,
            SeekOrigin loc) => throw new NotSupportedException();
    }
}
