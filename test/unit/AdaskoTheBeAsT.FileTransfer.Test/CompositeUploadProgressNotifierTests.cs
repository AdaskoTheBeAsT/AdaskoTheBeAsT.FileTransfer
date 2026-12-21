using System.Collections.Concurrent;

namespace AdaskoTheBeAsT.FileTransfer.Test;

public sealed class CompositeUploadProgressNotifierTests
{
    [Fact]
    public async Task ZeroTransportsReturnsNullUploadProgressInstance()
    {
        var notifier = new CompositeUploadProgressNotifier([]);
        var progress = notifier.ForUser("user-1", Guid.NewGuid());

        progress.Should().BeSameAs(NullUploadProgress.Instance);
        await progress.ReportAsync(new UploadProgress(UploadStage.Receiving), TestContext.Current.CancellationToken);
        await ((IUploadFileProgress)progress).ReportFileAsync(
            new UploadFileProgress(1, UploadStage.Receiving, UploadFileStageStatus.InProgress),
            TestContext.Current.CancellationToken);
        await ((IUploadStorageProgress)progress).ReportStorageTargetAsync(
            new UploadStorageTargetProgress(1, "primary", UploadStorageTargetStatus.InProgress, 10, 100, 10),
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public void SingleTransportReturnsTransportSinkDirectlyWithoutWrapping()
    {
        var sink = new RecordingFullSink();
        var transport = new StubTransport((
            _,
            _) => sink);
        var notifier = new CompositeUploadProgressNotifier([transport]);

        var resolved = notifier.ForUser("user-1", Guid.NewGuid());

        resolved.Should().BeSameAs(sink);
    }

    [Fact]
    public async Task MultipleTransportsFanOutBatchFileAndStorageTargetProgressWithLspForwarding()
    {
        var opId = Guid.NewGuid();
        var fullSink = new RecordingFullSink();
        var basicSink = new RecordingBasicSink();
        var notifier = new CompositeUploadProgressNotifier(
        [
            new StubTransport((
                user,
                id) =>
            {
                user.Should().Be("user-42");
                id.Should().Be(opId);
                return fullSink;
            }),
            new StubTransport((
                _,
                _) => basicSink),
        ]);

        var composite = notifier.ForUser("user-42", opId);
        composite.Should().BeAssignableTo<IUploadFileProgress>();
        composite.Should().BeAssignableTo<IUploadMimeDetectorProgress>();
        composite.Should().BeAssignableTo<IUploadScannerProgress>();
        composite.Should().BeAssignableTo<IUploadStorageProgress>();

        var batchUpdate = new UploadProgress(UploadStage.Storing, 1, 50, 100);
        var fileUpdate = new UploadFileProgress(1, UploadStage.Storing, UploadFileStageStatus.InProgress, 50, 100);
        var detectorUpdate = new UploadMimeDetectorProgress(
            1,
            "libmagic",
            UploadMimeDetectorStatus.Completed,
            "application/pdf",
            ".pdf",
            true);
        var scannerUpdate = new UploadScannerProgress(
            1,
            "ClamAV",
            UploadScannerStatus.Completed,
            ScanVerdict.Clean,
            DurationMilliseconds: 12.5,
            RulesOrDatabaseVersion: "db-1");
        var targetUpdate = new UploadStorageTargetProgress(
            1,
            "s3",
            UploadStorageTargetStatus.InProgress,
            50,
            100,
            25);

        await UploadPipeline.ReportAsync(composite, batchUpdate, TestContext.Current.CancellationToken);
        await UploadPipeline.ReportFileAsync(composite, fileUpdate, TestContext.Current.CancellationToken);
        await UploadPipeline.ReportMimeDetectorAsync(composite, detectorUpdate, TestContext.Current.CancellationToken);
        await UploadPipeline.ReportScannerAsync(composite, scannerUpdate, TestContext.Current.CancellationToken);
        await UploadPipeline.ReportStorageTargetAsync(composite, targetUpdate, TestContext.Current.CancellationToken);

        fullSink.Batch.Should().ContainSingle().Which.Should().Be(batchUpdate);
        basicSink.Batch.Should().ContainSingle().Which.Should().Be(batchUpdate);
        fullSink.Files.Should().ContainSingle().Which.Should().Be(fileUpdate);
        fullSink.Detectors.Should().ContainSingle().Which.Should().Be(detectorUpdate);
        fullSink.Scanners.Should().ContainSingle().Which.Should().Be(scannerUpdate);
        fullSink.Targets.Should().ContainSingle().Which.Should().Be(targetUpdate);
    }

    [Fact]
    public async Task FailingTransportIsIsolatedFromHealthySiblingTransport()
    {
        var healthySink = new RecordingFullSink();
        var notifier = new CompositeUploadProgressNotifier(
        [
            new StubTransport((
                _,
                _) => new ThrowingSink()),
            new StubTransport((
                _,
                _) => healthySink),
        ]);

        var composite = notifier.ForUser("user-1", Guid.NewGuid());
        var batchUpdate = new UploadProgress(UploadStage.Completed);
        var fileUpdate = new UploadFileProgress(1, UploadStage.Storing, UploadFileStageStatus.Completed, 10, 10);
        var targetUpdate = new UploadStorageTargetProgress(1, "disk", UploadStorageTargetStatus.Completed, 10, 10, 10);

        await composite.ReportAsync(batchUpdate, TestContext.Current.CancellationToken);
        await ((IUploadFileProgress)composite).ReportFileAsync(fileUpdate, TestContext.Current.CancellationToken);
        await ((IUploadStorageProgress)composite).ReportStorageTargetAsync(
            targetUpdate,
            TestContext.Current.CancellationToken);

        healthySink.Batch.Should().ContainSingle().Which.Should().Be(batchUpdate);
        healthySink.Files.Should().ContainSingle().Which.Should().Be(fileUpdate);
        healthySink.Targets.Should().ContainSingle().Which.Should().Be(targetUpdate);
    }

    [Fact]
    public void EventFactoriesMapAllFieldsConsistently()
    {
        var opId = Guid.NewGuid();
        var batch = UploadProgressEvent.From(opId, new UploadProgress(UploadStage.Storing, 2, 25, 100));
        batch.Should().Be(new UploadProgressEvent(opId, "Storing", 2, 25, 100, 25));

        var file = UploadFileProgressEvent.From(
            opId,
            new UploadFileProgress(2, UploadStage.Scanning, UploadFileStageStatus.Completed, 100, 100));
        file.Should().Be(new UploadFileProgressEvent(opId, 2, "Scanning", "Completed", 100, 100, 100));

        var target = UploadStorageTargetProgressEvent.From(
            opId,
            new UploadStorageTargetProgress(1, "azure", UploadStorageTargetStatus.Failed, 40, 100, 20, "timeout"));
        target.Should().Be(
            new UploadStorageTargetProgressEvent(opId, 1, "azure", "Failed", 40, 100, 40, 20, 20, "timeout"));

        var detector = UploadMimeDetectorProgressEvent.From(
            opId,
            new UploadMimeDetectorProgress(1, "libmagic", UploadMimeDetectorStatus.Completed, "text/plain", ".txt", true));
        detector.Should().Be(
            new UploadMimeDetectorProgressEvent(opId, 1, "libmagic", "Completed", "text/plain", ".txt", true, null));

        var scanner = UploadScannerProgressEvent.From(
            opId,
            new UploadScannerProgress(
                1,
                "ClamAV",
                UploadScannerStatus.Completed,
                ScanVerdict.Infected,
                Detail: "Eicar",
                DurationMilliseconds: 15.5,
                RulesOrDatabaseVersion: "db-2"));
        scanner.Should().Be(
            new UploadScannerProgressEvent(opId, 1, "ClamAV", "Completed", "Infected", "Eicar", null, 15.5, "db-2"));
    }

    [Fact]
    public void RejectsNullTransportEntriesAndEmptyUserId()
    {
        Action nullEntry = () => _ = new CompositeUploadProgressNotifier([null!]);
        nullEntry.Should().ThrowExactly<ArgumentException>();

        var notifier = new CompositeUploadProgressNotifier([]);
        Action blankUser = () => _ = notifier.ForUser("   ", Guid.NewGuid());
        blankUser.Should().ThrowExactly<ArgumentException>();
    }

    private sealed class StubTransport(Func<string, Guid, IUploadProgress> factory) : IUploadProgressTransport
    {
        public IUploadProgress ForUser(
            string userId,
            Guid operationId) => factory(userId, operationId);
    }

    private sealed class RecordingBasicSink : IUploadProgress
    {
        public ConcurrentQueue<UploadProgress> Batch { get; } = new();

        public ValueTask ReportAsync(
            UploadProgress progress,
            CancellationToken cancellationToken)
        {
            Batch.Enqueue(progress);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingFullSink :
        IUploadFileProgress,
        IUploadMimeDetectorProgress,
        IUploadScannerProgress,
        IUploadStorageProgress
    {
        public ConcurrentQueue<UploadProgress> Batch { get; } = new();

        public ConcurrentQueue<UploadFileProgress> Files { get; } = new();

        public ConcurrentQueue<UploadMimeDetectorProgress> Detectors { get; } = new();

        public ConcurrentQueue<UploadScannerProgress> Scanners { get; } = new();

        public ConcurrentQueue<UploadStorageTargetProgress> Targets { get; } = new();

        public ValueTask ReportAsync(
            UploadProgress progress,
            CancellationToken cancellationToken)
        {
            Batch.Enqueue(progress);
            return ValueTask.CompletedTask;
        }

        public ValueTask ReportFileAsync(
            UploadFileProgress progress,
            CancellationToken cancellationToken)
        {
            Files.Enqueue(progress);
            return ValueTask.CompletedTask;
        }

        public ValueTask ReportMimeDetectorAsync(
            UploadMimeDetectorProgress progress,
            CancellationToken cancellationToken)
        {
            Detectors.Enqueue(progress);
            return ValueTask.CompletedTask;
        }

        public ValueTask ReportScannerAsync(
            UploadScannerProgress progress,
            CancellationToken cancellationToken)
        {
            Scanners.Enqueue(progress);
            return ValueTask.CompletedTask;
        }

        public ValueTask ReportStorageTargetAsync(
            UploadStorageTargetProgress progress,
            CancellationToken cancellationToken)
        {
            Targets.Enqueue(progress);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ThrowingSink :
        IUploadFileProgress,
        IUploadMimeDetectorProgress,
        IUploadScannerProgress,
        IUploadStorageProgress
    {
        public ValueTask ReportAsync(
            UploadProgress progress,
            CancellationToken cancellationToken) =>
            ValueTask.FromException(new InvalidOperationException("Transport failed."));

        public ValueTask ReportFileAsync(
            UploadFileProgress progress,
            CancellationToken cancellationToken) =>
            ValueTask.FromException(new InvalidOperationException("Transport failed."));

        public ValueTask ReportMimeDetectorAsync(
            UploadMimeDetectorProgress progress,
            CancellationToken cancellationToken) =>
            ValueTask.FromException(new InvalidOperationException("Transport failed."));

        public ValueTask ReportScannerAsync(
            UploadScannerProgress progress,
            CancellationToken cancellationToken) =>
            ValueTask.FromException(new InvalidOperationException("Transport failed."));

        public ValueTask ReportStorageTargetAsync(
            UploadStorageTargetProgress progress,
            CancellationToken cancellationToken) =>
            ValueTask.FromException(new InvalidOperationException("Transport failed."));
    }
}
