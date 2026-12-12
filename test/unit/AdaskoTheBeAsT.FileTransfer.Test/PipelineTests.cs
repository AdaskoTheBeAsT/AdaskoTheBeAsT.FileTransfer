using System.Text;

namespace AdaskoTheBeAsT.FileTransfer.Test;

public sealed class PipelineTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "uploads-tests-" + Guid.NewGuid().ToString("N"));

    private static readonly UploadLimits Limits = new()
    {
        MaxFileBytes = 1024,
        MaxBatchBytes = 2048
    };

    private string Staging => Path.Combine(_root, "staging");
    private string Final => Path.Combine(_root, "final");

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public void RejectsInvalidStagingOptions(
        long byteBudget,
        int maxConcurrent)
    {
        Action create = () => _ = new UploadStaging(
            new()
            {
                Directory = Staging,
                ByteBudget = byteBudget,
                MaxConcurrent = maxConcurrent,
            });

        create.Should().ThrowExactly<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("text/*")]
    [InlineData("text/plain; charset=utf-8")]
    public void RequiresAtLeastOneExactMediaType(string? mediaType)
    {
        Action create = () => _ = new UploadMimePolicy(
            new TestMimeDetector("text/plain"),
            new() { AllowedMimeTypes = mediaType is null ? [] : [mediaType] });

        create.Should().ThrowExactly<ArgumentException>();
    }

    [Fact]
    public async Task ScansEveryFileBeforeOpeningAnyFinalDestination()
    {
        var scanner = new TestScanner(ScanVerdict.Clean, ScanVerdict.Clean);
        var backend = new DirectoryUploadStorage(Final);
        var stages = new RecordingProgress();
        var token = TestContext.Current.CancellationToken;
        var result = await Pipeline(scanner).RunAsync(Receive("one\n", "two\n"), backend, Limits, stages, token);

        scanner.Seen.Should().Equal("one\n", "two\n");
        stages.Stages.Should().Equal(
            UploadStage.Receiving,
            UploadStage.CheckingMime,
            UploadStage.Scanning,
            UploadStage.CheckingMime,
            UploadStage.Scanning,
            UploadStage.Storing,
            UploadStage.Storing,
            UploadStage.Storing,
            UploadStage.Storing,
            UploadStage.Completed);
        stages.Updates.Where(update => update.Stage == UploadStage.Storing).Select(update => update.Percentage)
            .Should().Equal(0, 50, 50, 100);
        result.Files.Should().HaveCount(2);
        foreach (var (file, index) in result.Files.Select((
                     file,
                     index) => (file, index)))
        {
            file.File.Original.FileName.Should().Be("../client-name.txt");
            Guid.TryParseExact(file.Storage.Id, "N", out _).Should().BeTrue();
            file.File.MimeType.Should().Be("text/plain");
            (await File.ReadAllTextAsync(Path.Combine(Final, file.Storage.Id), token)).Should().Be(scanner.Seen[index]);
        }

        Directory.EnumerateFileSystemEntries(Staging).Should().BeEmpty();
    }

    [Theory]
    [InlineData(ScanVerdict.Infected, UploadError.Malware)]
    [InlineData(ScanVerdict.Incomplete, UploadError.ScanIncomplete)]
    [InlineData(ScanVerdict.Unavailable, UploadError.ScannerUnavailable)]
    public async Task RefusesTheWholeBatchIfALaterFileIsNotClean(
        ScanVerdict verdict,
        UploadError error)
    {
        var scanner = new TestScanner(ScanVerdict.Clean, verdict);
        Func<Task> receive = () => Pipeline(scanner)
            .RunAsync(
                Receive("one\n", "two\n"),
                new DirectoryUploadStorage(Final),
                Limits,
                cancellationToken: TestContext.Current.CancellationToken);

        var outcome = await receive.Should().ThrowExactlyAsync<UploadRejectedException>();
        outcome.Which.Error.Should().Be(error);
        scanner.Seen.Should().HaveCount(2);
        Directory.Exists(Final).Should().BeFalse();
        Directory.EnumerateFileSystemEntries(Staging).Should().BeEmpty();
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData(null)]
    public async Task MimeFailureStopsBeforeScanning(string? detectedType)
    {
        var scanner = new TestScanner(ScanVerdict.Clean);
        var pipeline = new UploadPipeline(
            new UploadStaging(new() { Directory = Staging }),
            new UploadMimePolicy(new TestMimeDetector(detectedType), new() { AllowedMimeTypes = ["application/pdf"] }),
            scanner);
        Func<Task> receive = () => pipeline
            .RunAsync(
                Receive("plain text\n"),
                new DirectoryUploadStorage(Final),
                Limits,
                cancellationToken: TestContext.Current.CancellationToken);

        var outcome = await receive.Should().ThrowExactlyAsync<UploadRejectedException>();
        outcome.Which.Error.Should().Be(UploadError.MimeNotAllowed);
        scanner.Seen.Should().BeEmpty();
        Directory.Exists(Final).Should().BeFalse();
        Directory.EnumerateFileSystemEntries(Staging).Should().BeEmpty();
    }

    [Fact]
    public async Task AppliesVerifiedScannerLimitAndRejectsOneByteOver()
    {
        var scanner = new TestScanner(ScanVerdict.Clean) { MaximumFileBytes = 7 };
        var pipeline = Pipeline(scanner);
        pipeline.EffectiveLimits(Limits).MaxFileBytes.Should().Be(7);
        var token = TestContext.Current.CancellationToken;
        var result = await pipeline.RunAsync(
            Receive("123456\n"),
            new DirectoryUploadStorage(Final),
            Limits,
            cancellationToken: token);
        result.Files.Should().ContainSingle().Which.File.Length.Should().Be(7);
        Func<Task> receive = () =>
            pipeline.RunAsync(
                Receive("1234567\n"),
                new DirectoryUploadStorage(Final),
                Limits,
                cancellationToken: token);
        var outcome = await receive.Should().ThrowExactlyAsync<UploadRejectedException>();
        outcome.Which.Error.Should().Be(UploadError.TooLarge);
        scanner.Seen.Should().ContainSingle();
        Directory.EnumerateFiles(Final).Should().ContainSingle();
        Directory.EnumerateFileSystemEntries(Staging).Should().BeEmpty();
        Action getLimits = () => pipeline.EffectiveLimits(
            new UploadLimits
            {
                MaxFileBytes = 2_147_483_649L,
                MaxBatchBytes = 2_147_483_649L,
            });
        getLimits.Should().ThrowExactly<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RollsBackConfirmedFilesOnStorageFailureOrCancellation(bool cancel)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var scanner = new TestScanner(ScanVerdict.Clean, ScanVerdict.Clean);
        var backend = new BrokenStorage(new DirectoryUploadStorage(Final), cancel ? cts : null);
        var stages = new RecordingProgress();
        Func<Task> action = () => Pipeline(scanner).RunAsync(
            Receive("one\n", "two\n"),
            backend,
            Limits,
            stages,
            cts.Token);
        if (cancel)
        {
            await action.Should().ThrowAsync<OperationCanceledException>();
        }
        else
        {
            await action.Should().ThrowExactlyAsync<IOException>();
        }

        stages.Stages[^1].Should().Be(cancel ? UploadStage.Canceled : UploadStage.Failed);
        stages.Updates.Where(update => update.Stage == UploadStage.Storing).Select(update => update.Percentage)
            .Should().Equal(0, 50, 50, 75);
        backend.Deleted.Should().ContainSingle();
        Directory.EnumerateFiles(Final).Should().BeEmpty();
        Directory.EnumerateFileSystemEntries(Staging).Should().BeEmpty();
    }

    [Fact]
    public async Task StagingAdmissionDoesNotReadTheSecondBodyWhenBusyAndSkipsActiveDirectories()
    {
        var staging = new UploadStaging(
            new()
            {
                Directory = Staging,
                MaxConcurrent = 1
            });
        var scanner = new TestScanner(ScanVerdict.Clean);
        var pipeline = new UploadPipeline(staging, TextMimePolicy(), scanner);
        var backend = new DirectoryUploadStorage(Final);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unblock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ongoing = pipeline.RunAsync(
            async (
                workspace,
                ct) =>
            {
                await Receive("active\n")(workspace, ct);
                ready.SetResult();
                await unblock.Task.WaitAsync(ct);
                return [];
            },
            backend,
            Limits,
            cancellationToken: deadline.Token);

        await ready.Task.WaitAsync(deadline.Token);
        try
        {
            var active = Directory.GetDirectories(Staging).Should().ContainSingle().Which;
            var stale = Directory.CreateDirectory(Path.Combine(Staging, "upload-" + Guid.NewGuid().ToString("N")));
            var old = DateTime.UtcNow.AddDays(-2);
            Directory.SetLastWriteTimeUtc(stale.FullName, old);
            Directory.SetLastWriteTimeUtc(active, old);
            staging.RemoveAbandonedWorkspaces(TimeSpan.FromHours(1)).Should().Be(1);
            Directory.GetDirectories(Staging).Should().ContainSingle().Which.Should().Be(active);

            Func<Task> receive = () =>
                pipeline.RunAsync(
                    (
                        _,
                        _) => throw new InvalidOperationException("Body must not be read."),
                    backend,
                    Limits,
                    cancellationToken: deadline.Token);
            var busy = await receive.Should().ThrowExactlyAsync<UploadRejectedException>();
            busy.Which.Error.Should().Be(UploadError.Busy);
        }
        finally
        {
            unblock.TrySetResult();
            await ongoing;
        }

        Directory.EnumerateFileSystemEntries(Staging).Should().BeEmpty();
    }

    private UploadPipeline Pipeline(IUploadScanner scanner) =>
        new(new UploadStaging(new() { Directory = Staging }), TextMimePolicy(), scanner);

    private static UploadMimePolicy TextMimePolicy() =>
        new(new TestMimeDetector("text/plain"), new() { AllowedMimeTypes = ["TEXT/PLAIN"] });

    private static Func<UploadWorkspace, CancellationToken, Task<IReadOnlyList<UploadField>>> Receive(
        params string[] values) =>
        async (
            workspace,
            token) =>
        {
            foreach (var value in values)
            {
                var (_, output) = workspace.CreateFile(new IncomingUpload("files", "../client-name.txt"));
                await using (output)
                {
                    await output.WriteAsync(Encoding.UTF8.GetBytes(value), token);
                }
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

    private sealed class TestMimeDetector(string? type) : IUploadMimeDetector
    {
        public async ValueTask<string?> DetectAsync(
            Stream source,
            CancellationToken cancellationToken)
        {
            source.Position.Should().Be(0);
            await source.ReadExactlyAsync(new byte[1], cancellationToken);
            return type;
        }
    }

    private sealed class TestScanner(params ScanVerdict[] verdicts) : IUploadScanner
    {
        public long MaximumFileBytes { get; init; } = UploadLimits.MaximumFileBytes;
        public List<string> Seen { get; } = [];

        public async Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken)
        {
            using var reader = new StreamReader(source, leaveOpen: true);
            Seen.Add(await reader.ReadToEndAsync(cancellationToken));
            source.Position.Should().Be(length);
            return verdicts[Seen.Count - 1];
        }
    }

    private sealed class RecordingProgress : IUploadProgress
    {
        public List<UploadProgress> Updates { get; } = [];
        public UploadStage[] Stages => Updates.Select(update => update.Stage).ToArray();

        public ValueTask ReportAsync(
            UploadProgress update,
            CancellationToken cancellationToken)
        {
            Updates.Add(update);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class BrokenStorage(
        DirectoryUploadStorage wrapped,
        CancellationTokenSource? cancel) : IUploadStorage
    {
        private bool _stored;
        public List<StorageReceipt> Deleted { get; } = [];

        public Task<StorageReceipt> StoreAsync(
            ValidatedUpload file,
            Stream source,
            IProgress<long> progress,
            CancellationToken cancellationToken)
        {
            if (_stored)
            {
                progress.Report(file.Length / 2);
                progress.Report(file.Length);
            }

            return StoreAsync(file, source, cancellationToken);
        }

        public Task<StorageReceipt> StoreAsync(
            ValidatedUpload file,
            Stream source,
            CancellationToken cancellationToken)
        {
            if (_stored)
            {
                cancel?.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
                throw new IOException("Simulated backend error.");
            }

            _stored = true;
            return wrapped.StoreAsync(file, source, cancellationToken);
        }

        public Task DeleteAsync(
            StorageReceipt receipt,
            CancellationToken cancellationToken)
        {
            cancellationToken.IsCancellationRequested.Should().BeFalse();
            Deleted.Add(receipt);
            return wrapped.DeleteAsync(receipt, cancellationToken);
        }
    }
}
