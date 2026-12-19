using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.Messaging.Abstractions;
using AdaskoTheBeAsT.Storage.Abstractions;
using Moq;

namespace AdaskoTheBeAsT.FileTransfer.AsyncScan.Test;

public sealed class AsyncScanRemainingCoverageTests
{
    [Fact]
    public async Task ConsumerWorkersResolveBothResolverAndDirectMessageSourcesDuringExecutionAsync()
    {
        var ct = TestContext.Current.CancellationToken;

        static Mock<IMessageSource> CreateCancelingSource(CancellationTokenSource stopCts)
        {
            var source = new Mock<IMessageSource>(MockBehavior.Strict);
            source
                .Setup(s => s.ReceiveAsync(It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .Returns((int _, TimeSpan _, CancellationToken token) =>
                {
                    stopCts.Cancel();
                    token.ThrowIfCancellationRequested();
                    return Task.FromResult<IReadOnlyList<IMessageLease>>([]);
                });
            return source;
        }

        // 1. StorageEventDirectUploadConsumerWorker via resolver
        var handlerMock = new Mock<IStorageEventDirectUploadHandler>(MockBehavior.Strict);
        using (var stopCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var src = CreateCancelingSource(stopCts);
            var resolver = new Mock<IMessageSourceResolver>(MockBehavior.Strict);
            resolver.Setup(r => r.GetRequiredSource("storage-events")).Returns(src.Object);
            using var worker = new StorageEventDirectUploadConsumerWorker(
                handlerMock.Object,
                sourceResolver: resolver.Object,
                options: new StorageEventDirectUploadConsumerOptions { StorageEventSourceName = "storage-events" });
            await worker.StartAsync(stopCts.Token);
            if (worker.ExecuteTask is { } exec)
            {
                await exec;
            }

            await worker.StopAsync(ct);
            resolver.Verify(r => r.GetRequiredSource("storage-events"), Times.Once);
        }

        // 2. StorageEventDirectUploadConsumerWorker via directSource
        using (var stopCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var src = CreateCancelingSource(stopCts);
            using var worker = new StorageEventDirectUploadConsumerWorker(
                handlerMock.Object,
                directSource: src.Object);
            await worker.StartAsync(stopCts.Token);
            if (worker.ExecuteTask is { } exec)
            {
                await exec;
            }

            await worker.StopAsync(ct);
        }

        // 3. FileScanVerdictConsumerWorker via resolver
        var processorMock = new Mock<IFileScanVerdictProcessor>(MockBehavior.Strict);
        using (var stopCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var src = CreateCancelingSource(stopCts);
            var resolver = new Mock<IMessageSourceResolver>(MockBehavior.Strict);
            resolver.Setup(r => r.GetRequiredSource("verdicts")).Returns(src.Object);
            using var worker = new FileScanVerdictConsumerWorker(
                processorMock.Object,
                sourceResolver: resolver.Object,
                options: new FileScanVerdictConsumerOptions { VerdictSourceName = "verdicts" });
            await worker.StartAsync(stopCts.Token);
            if (worker.ExecuteTask is { } exec)
            {
                await exec;
            }

            await worker.StopAsync(ct);
            resolver.Verify(r => r.GetRequiredSource("verdicts"), Times.Once);
        }

        // 4. FileScanVerdictConsumerWorker via directSource
        using (var stopCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var src = CreateCancelingSource(stopCts);
            using var worker = new FileScanVerdictConsumerWorker(
                processorMock.Object,
                directSource: src.Object);
            await worker.StartAsync(stopCts.Token);
            if (worker.ExecuteTask is { } exec)
            {
                await exec;
            }

            await worker.StopAsync(ct);
        }
    }

    [Fact]
    public async Task StorageEventHandlerIgnoresPendingScanJobWithNoFilesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var emptyFilesJob = new UploadJob
        {
            JobId = Guid.NewGuid(),
            OwnerId = "alice",
            Mode = UploadJobMode.DirectToCloud,
            Status = UploadJobStatus.PendingScan,
            PipelineName = "default",
            QuarantineTargetName = "q",
            DestinationTargetName = "d",
            Files = [],
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };

        var storeMock = new Mock<IUploadJobStore>(MockBehavior.Strict);
        storeMock
            .Setup(s => s.FindByQuarantineObjectKeyAsync("obj-1", ct))
            .Returns(ValueTask.FromResult<UploadJob?>(emptyFilesJob));
        storeMock
            .Setup(s => s.TryUpdateAsync(emptyFilesJob.JobId, It.IsAny<Func<UploadJob, UploadJob?>>(), ct))
            .Returns((Guid _, Func<UploadJob, UploadJob?> transform, CancellationToken _) =>
                ValueTask.FromResult(transform(emptyFilesJob)));

        var scopeFactory = new Mock<IUploadExecutionScopeFactory>(MockBehavior.Strict);
        var dispatcher = new Mock<IUploadJobDispatcherSelector>(MockBehavior.Strict);
        var handler = new DefaultStorageEventDirectUploadHandler(
            scopeFactory.Object,
            storeMock.Object,
            dispatcher.Object);

        var storageEvent = new StorageObjectEvent
        {
            Provider = StorageEventProvider.AwsS3,
            StoreName = "q",
            ContainerOrBucketName = "quarantine",
            ObjectKey = "obj-1",
            ContentLength = 10,
            VersionId = "v1",
        };

        var outcome = await handler.HandleAsync(storageEvent, ct);
        outcome.Should().Be(StorageEventHandlingStatus.Ignored);
    }
}
