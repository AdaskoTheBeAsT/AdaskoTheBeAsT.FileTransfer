using System.Net;
using System.Text;
using AdaskoTheBeAsT.FileScan.Contracts;
using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Messaging.Abstractions;
using AdaskoTheBeAsT.Messaging.Webhook;
using AdaskoTheBeAsT.Storage.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using FileScanVerdict = AdaskoTheBeAsT.FileScan.Contracts.ScanVerdict;
using FileTransferScanVerdict = AdaskoTheBeAsT.FileTransfer.ScanVerdict;

namespace AdaskoTheBeAsT.FileTransfer.AsyncScan.Test;

public sealed class AsyncScanCoverageTests
{
    [Fact]
    public void ServiceCollectionAndBuilderExtensionsRegisterAllAsyncScanServicesAndValidateNulls()
    {
        Action nullSc1 = () => ((IServiceCollection)null!).AddMessagingAsyncScanDispatcher();
        nullSc1.Should().ThrowExactly<ArgumentNullException>();
        Action nullB1 = () => ((IFileTransferBuilder)null!).AddMessagingAsyncScanDispatcher();
        nullB1.Should().ThrowExactly<ArgumentNullException>();
        Action nullSc2 = () => ((IServiceCollection)null!).AddFileScanVerdictProcessor();
        nullSc2.Should().ThrowExactly<ArgumentNullException>();
        Action nullB2 = () => ((IFileTransferBuilder)null!).AddFileScanVerdictProcessor();
        nullB2.Should().ThrowExactly<ArgumentNullException>();
        Action nullSc3 = () => ((IServiceCollection)null!).AddFileScanVerdictConsumer();
        nullSc3.Should().ThrowExactly<ArgumentNullException>();
        Action nullB3 = () => ((IFileTransferBuilder)null!).AddFileScanVerdictConsumer();
        nullB3.Should().ThrowExactly<ArgumentNullException>();
        Action nullSc4 = () => ((IServiceCollection)null!).AddStorageEventDirectUploadConsumer();
        nullSc4.Should().ThrowExactly<ArgumentNullException>();
        Action nullB4 = () => ((IFileTransferBuilder)null!).AddStorageEventDirectUploadConsumer();
        nullB4.Should().ThrowExactly<ArgumentNullException>();
        Action nullSc5 = () => ((IServiceCollection)null!).AddMessagingUploadEventPublisher();
        nullSc5.Should().ThrowExactly<ArgumentNullException>();
        Action nullB5 = () => ((IFileTransferBuilder)null!).AddMessagingUploadEventPublisher();
        nullB5.Should().ThrowExactly<ArgumentNullException>();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new Mock<IMessagePublisher>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<IMessageSource>(MockBehavior.Strict).Object);

        services.AddFileTransfer(ft => ft
            .AddMessagingAsyncScanDispatcher(o => o.ScanJobPublisherName = "jobs-pub")
            .AddFileScanVerdictProcessor()
            .AddFileScanVerdictConsumer(o => o.MaxBatchSize = 5)
            .AddStorageEventDirectUploadConsumer(o => o.MaxBatchSize = 5)
            .AddMessagingUploadEventPublisher(o => o.SubjectPrefix = "custom.uploads"));

        using var sp = services.BuildServiceProvider(validateScopes: true);
        sp.GetRequiredService<IAsyncScanDispatcher>().Should().BeOfType<MessagingAsyncScanDispatcher>();
        sp.GetRequiredService<IFileScanVerdictProcessor>().Should().BeOfType<FileScanVerdictProcessor>();
        sp.GetRequiredService<IVerdictEvaluator>().Should().BeOfType<DefaultVerdictEvaluator>();
        sp.GetRequiredService<IStorageEventDirectUploadHandler>().Should().BeOfType<DefaultStorageEventDirectUploadHandler>();
        sp.GetRequiredService<IUploadEventPublisher>().Should().BeOfType<MessagingUploadEventPublisher>();
        sp.GetServices<IHostedService>().Should().Contain(s => s is FileScanVerdictConsumerWorker);
        sp.GetServices<IHostedService>().Should().Contain(s => s is StorageEventDirectUploadConsumerWorker);
    }

    [Fact]
    public async Task FileScanVerdictProcessorCoversGuardsIgnoredStatesTerminalVerdictsAndScannerProgressAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var scopeFactory = new Mock<IUploadExecutionScopeFactory>(MockBehavior.Strict);
        var scopeMock = new Mock<IUploadExecutionScope>(MockBehavior.Strict);
        scopeMock.Setup(s => s.GetUploadStorageOrDefault(It.IsAny<string>())).Returns((IUploadStorage?)null);
        scopeMock.Setup(s => s.Dispose());
        scopeFactory.Setup(f => f.CreateScope()).Returns(scopeMock.Object);
        var store = new InMemoryUploadJobStore();
        var promo = new Mock<IUploadPromotionService>(MockBehavior.Strict);

        Action nullScope = () => _ = new FileScanVerdictProcessor(null!, store, promo.Object);
        nullScope.Should().ThrowExactly<ArgumentNullException>();
        Action nullStore = () => _ = new FileScanVerdictProcessor(scopeFactory.Object, null!, promo.Object);
        nullStore.Should().ThrowExactly<ArgumentNullException>();
        Action nullPromo = () => _ = new FileScanVerdictProcessor(scopeFactory.Object, store, null!);
        nullPromo.Should().ThrowExactly<ArgumentNullException>();

        var recordedProgress = new RecordingAsyncScanProgress();
        var progressNotifier = new Mock<IUploadProgressNotifier>(MockBehavior.Strict);
        progressNotifier.Setup(n => n.ForUser(It.IsAny<string>(), It.IsAny<Guid>())).Returns(recordedProgress);

        var runtime = new DefaultUploadJobRuntimeServices(progressNotifier: progressNotifier.Object);
        var processor = new FileScanVerdictProcessor(
            scopeFactory.Object,
            store,
            promo.Object,
            runtimeServices: runtime);

        (await processor.ProcessVerdictAsync(MakeResult("not-a-guid", "k", FileScanVerdict.Clean), ct))
            .Should().Be(VerdictProcessingOutcome.IgnoredUnknownJob);
        (await processor.ProcessVerdictAsync(MakeResult(Guid.NewGuid().ToString("D"), "k", FileScanVerdict.Clean), ct))
            .Should().Be(VerdictProcessingOutcome.IgnoredUnknownJob);

        var completedJob = MakeJob(Guid.NewGuid(), UploadJobStatus.Completed, "q-done");
        await store.CreateAsync(completedJob, ct);
        (await processor.ProcessVerdictAsync(MakeResult(completedJob.JobId.ToString("D"), "q-done", FileScanVerdict.Clean), ct))
            .Should().Be(VerdictProcessingOutcome.IgnoredAlreadyTerminal);

        var promotingJob = MakeJob(Guid.NewGuid(), UploadJobStatus.Promoting, "q-prom");
        await store.CreateAsync(promotingJob, ct);
        (await processor.ProcessVerdictAsync(MakeResult(promotingJob.JobId.ToString("D"), "q-prom", FileScanVerdict.Clean), ct))
            .Should().Be(VerdictProcessingOutcome.IgnoredAlreadyTerminal);

        var activeJob = MakeJob(Guid.NewGuid(), UploadJobStatus.Scanning, "q-1", secondObjectKey: "q-2");
        await store.CreateAsync(activeJob, ct);
        (await processor.ProcessVerdictAsync(MakeResult(activeJob.JobId.ToString("D"), "q-missing", FileScanVerdict.Clean), ct))
            .Should().Be(VerdictProcessingOutcome.IgnoredUnknownObject);

        var nestedResult = new ScanJobResult
        {
            JobId = activeJob.JobId.ToString("D"),
            StoreName = "quarantine",
            ObjectKey = "q-1",
            ScannedVersion = "v1",
            ScannedBytes = 10,
            Verdict = FileScanVerdict.Clean,
            Engines =
            [
                new ScanEngineResult(
                    "composite",
                    FileScanVerdict.Clean,
                    10,
                    "1.0",
                    "v1",
                    [],
                    SubResults:
                    [
                        new ScanEngineResult(
                            string.Empty,
                            FileScanVerdict.Clean,
                            10,
                            "1.0",
                            "db-1",
                            [new ScanFinding(string.Empty, "Info1"), new ScanFinding("Yara", "Rule2")],
                            Duration: TimeSpan.FromMilliseconds(12)),
                    ]),
            ],
            CompletedAtUtc = DateTimeOffset.UtcNow,
        };
        (await processor.ProcessVerdictAsync(nestedResult, ct)).Should().Be(VerdictProcessingOutcome.AwaitingMoreVerdicts);
        recordedProgress.Scanners.Should().Contain(s => s.ScannerName == "engine-0" && s.Detail == "Info1, Yara:Rule2");

        var incompleteJob = MakeJob(Guid.NewGuid(), UploadJobStatus.Scanning, "q-inc");
        await store.CreateAsync(incompleteJob, ct);
        (await processor.ProcessVerdictAsync(MakeResult(incompleteJob.JobId.ToString("D"), "q-inc", FileScanVerdict.Incomplete), ct))
            .Should().Be(VerdictProcessingOutcome.Rejected);

        var unavailJob = MakeJob(Guid.NewGuid(), UploadJobStatus.Scanning, "q-unav");
        await store.CreateAsync(unavailJob, ct);
        (await processor.ProcessVerdictAsync(MakeResult(unavailJob.JobId.ToString("D"), "q-unav", FileScanVerdict.Failed), ct))
            .Should().Be(VerdictProcessingOutcome.Failed);

        var infectedJob = MakeJob(Guid.NewGuid(), UploadJobStatus.Scanning, "q-inf");
        await store.CreateAsync(infectedJob, ct);
        (await processor.ProcessVerdictAsync(MakeResult(infectedJob.JobId.ToString("D"), "q-inf", FileScanVerdict.Infected), ct))
            .Should().Be(VerdictProcessingOutcome.Rejected);

        var defaultProcessor = new FileScanVerdictProcessor(scopeFactory.Object, store, promo.Object);
        (await defaultProcessor.ProcessVerdictAsync(MakeResult(Guid.NewGuid().ToString("D"), "none", FileScanVerdict.Clean), ct))
            .Should().Be(VerdictProcessingOutcome.IgnoredUnknownJob);
    }

    [Fact]
    public void VerdictEvaluatorCoversPrecedenceMergingBlankEngineNamesAndErrorMappings()
    {
        var evaluator = DefaultVerdictEvaluator.Instance;
        var job = MakeJob(Guid.NewGuid(), UploadJobStatus.Scanning, "q-eval");
        var file = job.Files[0] with
        {
            EngineVerdicts = new Dictionary<string, FileTransferScanVerdict>(StringComparer.OrdinalIgnoreCase)
            {
                ["engine-0"] = FileTransferScanVerdict.Unavailable,
            },
        };

        var result = new ScanJobResult
        {
            JobId = job.JobId.ToString("D"),
            StoreName = "quarantine",
            ObjectKey = "q-eval",
            ScannedVersion = "v1",
            ScannedBytes = 10,
            Verdict = FileScanVerdict.Clean,
            ErrorMessage = "partial warning",
            Engines =
            [
                new ScanEngineResult("  ", FileScanVerdict.Incomplete, 10, "1.0", "1", []),
                new ScanEngineResult("clamav", FileScanVerdict.Infected, 10, "1.0", "1", []),
            ],
            CompletedAtUtc = DateTimeOffset.UtcNow,
        };
        var eval = evaluator.Evaluate(job, file, result);
        eval.EffectiveVerdict.Should().Be(FileTransferScanVerdict.Infected);
        eval.Detail.Should().Be("partial warning");
        eval.MergedEngines["engine-0"].Should().Be(FileTransferScanVerdict.Incomplete);

        var unavailOnlyFile = job.Files[0] with
        {
            EngineVerdicts = new Dictionary<string, FileTransferScanVerdict>(StringComparer.OrdinalIgnoreCase)
            {
                ["e1"] = FileTransferScanVerdict.Clean,
            },
        };
        var unavailEval = evaluator.Evaluate(
            job,
            unavailOnlyFile,
            new ScanJobResult
            {
                JobId = job.JobId.ToString("D"),
                StoreName = "quarantine",
                ObjectKey = "q-eval",
                ScannedVersion = "v1",
                ScannedBytes = 10,
                Verdict = FileScanVerdict.Clean,
                Engines = [new ScanEngineResult("e1", FileScanVerdict.Failed, 10, "1.0", "1", [])],
                CompletedAtUtc = DateTimeOffset.UtcNow,
            });
        unavailEval.EffectiveVerdict.Should().Be(FileTransferScanVerdict.Unavailable);

        evaluator.MapErrorCode(FileTransferScanVerdict.Infected).Should().Be(nameof(UploadError.Malware));
        evaluator.MapErrorCode(FileTransferScanVerdict.Incomplete).Should().Be(nameof(UploadError.ScanIncomplete));
        evaluator.MapErrorCode(FileTransferScanVerdict.Unavailable).Should().Be(nameof(UploadError.ScannerUnavailable));
        evaluator.MapErrorMessage(FileTransferScanVerdict.Infected).Should().NotBeNullOrWhiteSpace();
        evaluator.MapErrorMessage(FileTransferScanVerdict.Incomplete).Should().NotBeNullOrWhiteSpace();
        evaluator.MapErrorMessage(FileTransferScanVerdict.Unavailable).Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task StorageEventDirectUploadHandlerCoversValidationMultiFileMatchingBusyAndOversizedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var scopeFactory = new Mock<IUploadExecutionScopeFactory>(MockBehavior.Strict);
        var scope = new Mock<IUploadExecutionScope>(MockBehavior.Strict);
        scope.Setup(s => s.GetUploadStorageOrDefault(It.IsAny<string>())).Returns((IUploadStorage?)null);
        scope.Setup(s => s.Dispose());
        scopeFactory.Setup(f => f.CreateScope()).Returns(scope.Object);
        var store = new InMemoryUploadJobStore();
        var selector = new Mock<IUploadJobDispatcherSelector>(MockBehavior.Strict);

        Action nullScope = () => _ = new DefaultStorageEventDirectUploadHandler(null!, store, selector.Object);
        nullScope.Should().ThrowExactly<ArgumentNullException>();
        Action nullStore = () => _ = new DefaultStorageEventDirectUploadHandler(scopeFactory.Object, null!, selector.Object);
        nullStore.Should().ThrowExactly<ArgumentNullException>();
        Action nullSel = () => _ = new DefaultStorageEventDirectUploadHandler(scopeFactory.Object, store, null!);
        nullSel.Should().ThrowExactly<ArgumentNullException>();

        var handler = new DefaultStorageEventDirectUploadHandler(scopeFactory.Object, store, selector.Object);

        (await handler.HandleAsync(
            new StorageObjectEvent
            {
                Provider = StorageEventProvider.AwsS3,
                StoreName = "quarantine",
                ContainerOrBucketName = "bucket",
                ObjectKey = "missing",
            },
            ct))
            .Should().Be(StorageEventHandlingStatus.Ignored);

        var job = MakeJob(Guid.NewGuid(), UploadJobStatus.PendingScan, "q-first", secondObjectKey: "q-second", mode: UploadJobMode.DirectToCloud);
        await store.CreateAsync(job, ct);
        selector
            .Setup(s => s.DispatchAsync(It.IsAny<UploadJob>(), ct))
            .ThrowsAsync(new UploadRejectedException(UploadError.Busy, "queue full"));

        var busyStatus = await handler.HandleAsync(
            new StorageObjectEvent
            {
                Provider = StorageEventProvider.AwsS3,
                StoreName = "quarantine",
                ContainerOrBucketName = "bucket",
                ObjectKey = "q-second",
                VersionId = "v99",
                ContentLength = 8,
            },
            ct);
        busyStatus.Should().Be(StorageEventHandlingStatus.QueueBusy);

        var updated = await store.GetAsync(job.JobId, ct);
        updated!.Files[1].QuarantineReceipt.Version.Should().Be("v99");
        updated.Files[1].File.Length.Should().Be(8);

        var oversizedJob = MakeJob(Guid.NewGuid(), UploadJobStatus.PendingScan, "q-over", mode: UploadJobMode.DirectToCloud);
        await store.CreateAsync(oversizedJob, ct);
        var overStatus = await handler.HandleAsync(
            new StorageObjectEvent
            {
                Provider = StorageEventProvider.AwsS3,
                StoreName = "quarantine",
                ContainerOrBucketName = "bucket",
                ObjectKey = "q-over",
                VersionId = null,
                ContentLength = 9999,
            },
            ct);
        overStatus.Should().Be(StorageEventHandlingStatus.RejectedOversized);
    }

    [Fact]
    public async Task MessagingDispatcherPublisherAndWorkersCoverDirectFallbacksAndMissingBrokerErrorsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new InMemoryUploadJobStore();

        Action nullWriter = () => _ = new MessagingAsyncScanDispatcher(null!);
        nullWriter.Should().ThrowExactly<ArgumentNullException>();

        var job = MakeJob(Guid.NewGuid(), UploadJobStatus.PendingScan, "q-direct");
        await store.CreateAsync(job, ct);

        var unconfiguredDispatcher = new MessagingAsyncScanDispatcher(store);
        Func<Task> noPubAct = () => unconfiguredDispatcher.DispatchAsync(job, ct);
        await noPubAct.Should().ThrowExactlyAsync<InvalidOperationException>();

        var published = new List<OutboundMessage>();
        var directPub = new Mock<IMessagePublisher>(MockBehavior.Strict);
        directPub
            .Setup(p => p.PublishAsync(It.IsAny<OutboundMessage>(), ct))
            .Callback<OutboundMessage, CancellationToken>((m, _) => published.Add(m))
            .Returns(Task.CompletedTask);
        var directDispatcher = new MessagingAsyncScanDispatcher(store, directPublisher: directPub.Object);
        await directDispatcher.DispatchAsync(job, ct);
        published.Should().ContainSingle();

        var unconfiguredEventPub = new MessagingUploadEventPublisher();
        var domainEvent = new UploadDomainEvent
        {
            EventId = Guid.NewGuid(),
            EventType = UploadEventType.UploadPromoted,
            OccurredAtUtc = DateTimeOffset.UtcNow,
            JobId = job.JobId,
            OwnerId = job.OwnerId,
            PipelineName = job.PipelineName,
            TargetName = job.DestinationTargetName,
        };
        Func<Task> noEventPub = () => unconfiguredEventPub.PublishAsync(domainEvent, ct).AsTask();
        await noEventPub.Should().ThrowExactlyAsync<InvalidOperationException>();

        var pubResolver = new Mock<IMessagePublisherResolver>(MockBehavior.Strict);
        pubResolver.Setup(r => r.GetRequiredPublisher(It.IsAny<string>())).Returns(directPub.Object);
        var resolverEventPub = new MessagingUploadEventPublisher(publisherResolver: pubResolver.Object);
        await resolverEventPub.PublishAsync(domainEvent, ct);
        published.Should().HaveCount(2);

        var processorMock = new Mock<IFileScanVerdictProcessor>(MockBehavior.Strict);
        Action nullProc = () => _ = new FileScanVerdictConsumerWorker(null!);
        nullProc.Should().ThrowExactly<ArgumentNullException>();
        using var verdictWorkerNoSrc = new FileScanVerdictConsumerWorker(processorMock.Object);
        Func<Task> startVerdictWorker = async () =>
        {
            await verdictWorkerNoSrc.StartAsync(ct);
            if (verdictWorkerNoSrc.ExecuteTask is not null)
            {
                await verdictWorkerNoSrc.ExecuteTask;
            }
        };
        await startVerdictWorker.Should().ThrowExactlyAsync<InvalidOperationException>();

        var handlerMock = new Mock<IStorageEventDirectUploadHandler>(MockBehavior.Strict);
        Action nullHandler = () => _ = new StorageEventDirectUploadConsumerWorker(null!);
        nullHandler.Should().ThrowExactly<ArgumentNullException>();
        using var storageWorkerNoSrc = new StorageEventDirectUploadConsumerWorker(handlerMock.Object);
        Func<Task> startStorageWorker = async () =>
        {
            await storageWorkerNoSrc.StartAsync(ct);
            if (storageWorkerNoSrc.ExecuteTask is not null)
            {
                await storageWorkerNoSrc.ExecuteTask;
            }
        };
        await startStorageWorker.Should().ThrowExactlyAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task WebhookEndpointRejectsNonNumericTimestampAndInvalidOrEmptyJsonPayloadsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        const string secret = "test-webhook-secret-key-0123456789";
        var processorMock = new Mock<IFileScanVerdictProcessor>(MockBehavior.Strict);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(processorMock.Object);
        await using var app = builder.Build();
        app.MapFileScanVerdictWebhook(
            "/webhooks/verdicts",
            o => o.Secret = secret);
        await app.StartAsync(ct);

        using var client = app.GetTestClient();

        using (var badTsReq = new HttpRequestMessage(HttpMethod.Post, "/webhooks/verdicts")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        })
        {
            badTsReq.Headers.Add(WebhookHmacSigner.DefaultTimestampHeaderName, "not-a-number");
            badTsReq.Headers.Add(WebhookHmacSigner.DefaultSignatureHeaderName, "sha256=deadbeef");
            using var resp = await client.SendAsync(badTsReq, ct);
            resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        const string badJson = "{not-valid-json";
        var badJsonSig = WebhookHmacSigner.Sign(secret, badJson, DateTimeOffset.UtcNow);
        using (var badJsonReq = new HttpRequestMessage(HttpMethod.Post, "/webhooks/verdicts")
        {
            Content = new StringContent(badJson, Encoding.UTF8, "application/json"),
        })
        {
            badJsonReq.Headers.Add(WebhookHmacSigner.DefaultTimestampHeaderName, badJsonSig.Timestamp);
            badJsonReq.Headers.Add(WebhookHmacSigner.DefaultSignatureHeaderName, badJsonSig.Signature);
            using var resp = await client.SendAsync(badJsonReq, ct);
            resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        const string nullJson = "null";
        var nullJsonSig = WebhookHmacSigner.Sign(secret, nullJson, DateTimeOffset.UtcNow);
        using (var nullJsonReq = new HttpRequestMessage(HttpMethod.Post, "/webhooks/verdicts")
        {
            Content = new StringContent(nullJson, Encoding.UTF8, "application/json"),
        })
        {
            nullJsonReq.Headers.Add(WebhookHmacSigner.DefaultTimestampHeaderName, nullJsonSig.Timestamp);
            nullJsonReq.Headers.Add(WebhookHmacSigner.DefaultSignatureHeaderName, nullJsonSig.Signature);
            using var resp = await client.SendAsync(nullJsonReq, ct);
            resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
    }

    private static UploadJob MakeJob(
        Guid jobId,
        UploadJobStatus status,
        string objectKey,
        string? secondObjectKey = null,
        UploadJobMode mode = UploadJobMode.CloudAsync)
    {
        var files = new List<UploadJobFile>
        {
            new(
                new ValidatedUpload(objectKey, new IncomingUpload("file", "a.bin"), "application/octet-stream", 10, Sha256: "abc"),
                new StorageReceipt(objectKey, "v1")),
        };
        if (secondObjectKey is not null)
        {
            files.Add(
                new UploadJobFile(
                    new ValidatedUpload(secondObjectKey, new IncomingUpload("file", "b.bin"), "application/octet-stream", 10),
                    new StorageReceipt(secondObjectKey, "v1")));
        }

        return new UploadJob
        {
            JobId = jobId,
            OwnerId = "owner-1",
            Mode = mode,
            Status = status,
            PipelineName = "default",
            QuarantineTargetName = "quarantine",
            DestinationTargetName = "destination",
            Files = files,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
        };
    }

    private static ScanJobResult MakeResult(
        string jobId,
        string objectKey,
        FileScanVerdict verdict) =>
        new()
        {
            JobId = jobId,
            StoreName = "quarantine",
            ObjectKey = objectKey,
            ScannedVersion = "v1",
            ScannedBytes = 10,
            Verdict = verdict,
            Engines = [],
            CompletedAtUtc = DateTimeOffset.UtcNow,
        };
}
