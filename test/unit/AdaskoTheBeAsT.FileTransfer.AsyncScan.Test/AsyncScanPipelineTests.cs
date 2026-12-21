using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using AdaskoTheBeAsT.FileScan.Contracts;
using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Messaging.Abstractions;
using AdaskoTheBeAsT.Messaging.Webhook;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;
using FileScanVerdict = AdaskoTheBeAsT.FileScan.Contracts.ScanVerdict;
using FileTransferScanVerdict = AdaskoTheBeAsT.FileTransfer.ScanVerdict;

namespace AdaskoTheBeAsT.FileTransfer.AsyncScan.Test;

public sealed class AsyncScanPipelineTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ft-asyncscan-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task MessagingAsyncScanDispatcher_PublishesClaimCheckScanJobsWithVersionPinningAndTransitionsJobAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new InMemoryUploadJobStore();
        var published = new List<OutboundMessage>();

        var publisher = new Mock<IMessagePublisher>(MockBehavior.Strict);
        publisher.Setup(p => p.PublishAsync(It.IsAny<OutboundMessage>(), ct))
            .Callback<OutboundMessage, CancellationToken>((
                m,
                _) => published.Add(m))
            .Returns(Task.CompletedTask);

        var resolver = new Mock<IMessagePublisherResolver>(MockBehavior.Strict);
        resolver.Setup(r => r.GetRequiredPublisher("scan-jobs")).Returns(publisher.Object);

        var job = CreateJob(Guid.NewGuid(), UploadJobMode.CloudAsync, "q-key-1", "v1", 42, expectedEngineCount: 1);
        await store.CreateAsync(job, ct);

        var dispatcher = new MessagingAsyncScanDispatcher(
            store,
            publisherResolver: resolver.Object,
            options: new MessagingAsyncScanDispatcherOptions
            {
                ScanJobPublisherName = "scan-jobs",
                ReplySinkName = "verdicts-webhook",
                QuarantineStoreNameMap =
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["quarantine"] = "s3-quarantine" },
            });

        await dispatcher.DispatchAsync(job, ct);

        published.Should().ContainSingle();
        var msg = published[0];
        msg.Subject.Should().Be("filescan.job");
        msg.PartitionKey.Should().Be(job.JobId.ToString("D"));
        msg.Headers.Should().ContainKey("filetransfer-sha256");

        var scanJob = JsonSerializer.Deserialize(msg.Body.Span, FileScanJsonSerializerContext.Default.ScanJob)!;
        scanJob.JobId.Should().Be(job.JobId.ToString("D"));
        scanJob.StoreName.Should().Be("s3-quarantine");
        scanJob.ObjectKey.Should().Be("q-key-1");
        scanJob.ExpectedVersion.Should().Be("v1");
        scanJob.ExpectedLength.Should().Be(42);
        scanJob.ReplySinkName.Should().Be("verdicts-webhook");

        var updated = await store.GetAsync(job.JobId, ct);
        updated!.Status.Should().Be(UploadJobStatus.Scanning);
    }

    [Fact]
    public async Task FileScanVerdictProcessor_TopologyBQuorum_WaitsForAllEnginesAndPromotesExactlyOnceAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (sp, store, events, quarantine, destination) = BuildTestEnvironment();
        await using var _ = sp;

        var payload = Encoding.UTF8.GetBytes("quorum-clean-payload");
        quarantine.Seed("q-quorum", "v10", payload);
        var job = CreateJob(
            Guid.NewGuid(),
            UploadJobMode.CloudAsync,
            "q-quorum",
            "v10",
            payload.Length,
            expectedEngineCount: 2);
        await store.CreateAsync(job, ct);

        var processor = sp.GetRequiredService<FileScanVerdictProcessor>();

        var clamVerdict = new ScanJobResult
        {
            JobId = job.JobId.ToString("D"),
            StoreName = "quarantine",
            ObjectKey = "q-quorum",
            ScannedVersion = "v10",
            ScannedBytes = payload.Length,
            Verdict = FileScanVerdict.Clean,
            Engines = [new ScanEngineResult("clamav", FileScanVerdict.Clean, payload.Length, "1.4", "27500", [])],
            CompletedAtUtc = DateTimeOffset.UtcNow,
        };

        var yaraVerdict = new ScanJobResult
        {
            JobId = job.JobId.ToString("D"),
            StoreName = "quarantine",
            ObjectKey = "q-quorum",
            ScannedVersion = "v10",
            ScannedBytes = payload.Length,
            Verdict = FileScanVerdict.Clean,
            Engines = [new ScanEngineResult("yarax", FileScanVerdict.Clean, payload.Length, "0.14", "42", [])],
            CompletedAtUtc = DateTimeOffset.UtcNow,
        };

        // First engine verdict alone waits for the second engine.
        var firstOutcome = await processor.ProcessVerdictAsync(clamVerdict, ct);
        firstOutcome.Should().Be(VerdictProcessingOutcome.AwaitingMoreVerdicts);
        (await store.GetAsync(job.JobId, ct))!.Status.Should().Be(UploadJobStatus.Scanning);
        destination.StoredCount.Should().Be(0);

        // Second engine completes quorum and promotes once.
        var secondOutcome = await processor.ProcessVerdictAsync(yaraVerdict, ct);
        secondOutcome.Should().Be(VerdictProcessingOutcome.Promoted);
        var finalJob = (await store.GetAsync(job.JobId, ct))!;
        finalJob.Status.Should().Be(UploadJobStatus.Completed);
        finalJob.Files[0].Verdict.Should().Be(FileTransferScanVerdict.Clean);
        finalJob.Files[0].EngineVerdicts.Should().ContainKeys("clamav", "yarax");
        destination.StoredCount.Should().Be(1);
        quarantine.DeletedKeys.Should().Contain("q-quorum");

        // Duplicate delivery is idempotently ignored.
        var duplicateOutcome = await processor.ProcessVerdictAsync(yaraVerdict, ct);
        duplicateOutcome.Should().Be(VerdictProcessingOutcome.IgnoredAlreadyTerminal);
        destination.StoredCount.Should().Be(1);

        events.Events.Select(e => e.EventType).Should().ContainInOrder(
            UploadEventType.ScanCompleted,
            UploadEventType.UploadPromoted);
    }

    [Fact]
    public async Task FileScanVerdictProcessor_ConcurrentQuorumVerdicts_PromoteStrictlyOnceAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (sp, store, _, quarantine, destination) = BuildTestEnvironment();
        await using var _ = sp;

        var payload = Encoding.UTF8.GetBytes("concurrent-quorum");
        quarantine.Seed("q-race", "v1", payload);
        var job = CreateJob(
            Guid.NewGuid(),
            UploadJobMode.CloudAsync,
            "q-race",
            "v1",
            payload.Length,
            expectedEngineCount: 2);
        await store.CreateAsync(job, ct);

        var processor = sp.GetRequiredService<FileScanVerdictProcessor>();

        var v1 = new ScanJobResult
        {
            JobId = job.JobId.ToString("D"),
            StoreName = "quarantine",
            ObjectKey = "q-race",
            ScannedVersion = "v1",
            ScannedBytes = payload.Length,
            Verdict = FileScanVerdict.Clean,
            Engines = [new ScanEngineResult("clamav", FileScanVerdict.Clean, payload.Length, "1.4", "1", [])],
            CompletedAtUtc = DateTimeOffset.UtcNow,
        };
        var v2 = v1 with
        {
            Engines = [new ScanEngineResult("yarax", FileScanVerdict.Clean, payload.Length, "0.14", "1", [])]
        };

        var outcomes = await Task.WhenAll(
            Task.Run(() => processor.ProcessVerdictAsync(v1, ct), ct),
            Task.Run(() => processor.ProcessVerdictAsync(v2, ct), ct));

        outcomes.Count(o => o == VerdictProcessingOutcome.Promoted).Should().Be(1);
        outcomes.Count(o => o == VerdictProcessingOutcome.AwaitingMoreVerdicts).Should().Be(1);
        destination.StoredCount.Should().Be(1);
    }

    [Fact]
    public async Task FileScanVerdictProcessor_RejectsToctouVersionMismatchAndInfectedImmediatelyAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (sp, store, events, quarantine, destination) = BuildTestEnvironment();
        await using var _ = sp;

        var payload = Encoding.UTF8.GetBytes("version-check");
        quarantine.Seed("q-toctou", "v-expected", payload);
        var job1 = CreateJob(
            Guid.NewGuid(),
            UploadJobMode.CloudAsync,
            "q-toctou",
            "v-expected",
            payload.Length,
            expectedEngineCount: 1);
        await store.CreateAsync(job1, ct);

        var processor = sp.GetRequiredService<FileScanVerdictProcessor>();
        var mismatchOutcome = await processor.ProcessVerdictAsync(
            new ScanJobResult
            {
                JobId = job1.JobId.ToString("D"),
                StoreName = "quarantine",
                ObjectKey = "q-toctou",
                ScannedVersion = "v-tampered",
                ScannedBytes = payload.Length,
                Verdict = FileScanVerdict.Clean,
                CompletedAtUtc = DateTimeOffset.UtcNow,
            },
            ct);

        mismatchOutcome.Should().Be(VerdictProcessingOutcome.Rejected);
        var rejectedJob = (await store.GetAsync(job1.JobId, ct))!;
        rejectedJob.Status.Should().Be(UploadJobStatus.Rejected);
        rejectedJob.ErrorCode.Should().Be(nameof(UploadError.ScanIncomplete));
        destination.StoredCount.Should().Be(0);
        quarantine.DeletedKeys.Should().Contain("q-toctou");

        // Infected verdict short-circuits Topology B quorum immediately (even with ExpectedEngineCount = 2).
        quarantine.Seed("q-infected", "v1", payload);
        var job2 = CreateJob(
            Guid.NewGuid(),
            UploadJobMode.CloudAsync,
            "q-infected",
            "v1",
            payload.Length,
            expectedEngineCount: 2);
        await store.CreateAsync(job2, ct);

        var infectedOutcome = await processor.ProcessVerdictAsync(
            new ScanJobResult
            {
                JobId = job2.JobId.ToString("D"),
                StoreName = "quarantine",
                ObjectKey = "q-infected",
                ScannedVersion = "v1",
                ScannedBytes = payload.Length,
                Verdict = FileScanVerdict.Infected,
                Engines =
                [
                    new ScanEngineResult(
                        "clamav",
                        FileScanVerdict.Infected,
                        payload.Length,
                        "1.4",
                        "1",
                        [new ScanFinding("clamav", "Test.Sig")])
                ],
                CompletedAtUtc = DateTimeOffset.UtcNow,
            },
            ct);

        infectedOutcome.Should().Be(VerdictProcessingOutcome.Rejected);
        (await store.GetAsync(job2.JobId, ct))!.ErrorCode.Should().Be(nameof(UploadError.Malware));
        events.Events.Count(e => e.EventType == UploadEventType.UploadRejected).Should().Be(2);
    }

    [Fact]
    public async Task MapFileScanVerdictWebhook_EnforcesHmacReplayWindowAndPromotesValidVerdictAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        const string secret = "super-secret-hmac-key-for-verdicts";
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        var quarantine = new MemoryDualStorage();
        var destination = new MemoryDualStorage();

        var payload = Encoding.UTF8.GetBytes("webhook-verified-file");
        quarantine.Seed("q-hook", "v7", payload);

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<TimeProvider>(fakeTime);
        builder.Services.AddKeyedSingleton<IUploadStorage>("quarantine", quarantine);
        builder.Services.AddKeyedSingleton<IDownloadStorage>("quarantine", quarantine);
        builder.Services.AddKeyedSingleton<IUploadStorage>("final", destination);
        builder.Services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddAsyncUploadProcessing()
            .AddFileScanVerdictProcessor());

        await using var app = builder.Build();
        app.MapFileScanVerdictWebhook(
            "/webhooks/filescan/verdict",
            o =>
            {
                o.Secret = secret;
                o.MaxClockSkew = TimeSpan.FromMinutes(5);
                o.MaxBodyBytes = 1024;
            });
        await app.StartAsync(ct);

        var store = app.Services.GetRequiredService<IUploadJobStore>();
        var job = CreateJob(
            Guid.NewGuid(),
            UploadJobMode.CloudAsync,
            "q-hook",
            "v7",
            payload.Length,
            expectedEngineCount: 1);
        await store.CreateAsync(job, ct);

        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var verdict = new ScanJobResult
        {
            JobId = job.JobId.ToString("D"),
            StoreName = "quarantine",
            ObjectKey = "q-hook",
            ScannedVersion = "v7",
            ScannedBytes = payload.Length,
            Verdict = FileScanVerdict.Clean,
            Engines = [new ScanEngineResult("composite", FileScanVerdict.Clean, payload.Length, "1.0", "v1", [])],
            CompletedAtUtc = fakeTime.GetUtcNow(),
        };
        var json = JsonSerializer.Serialize(verdict, FileScanJsonSerializerContext.Default.ScanJobResult);

        // 1. Missing headers -> 401.
        using var noSigResp = await http.PostAsync(
            "/webhooks/filescan/verdict",
            new StringContent(json, Encoding.UTF8, "application/json"),
            ct);
        noSigResp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // 2. Expired timestamp (> 5 min skew) -> 401.
        var stale = WebhookHmacSigner.Sign(secret, json, fakeTime.GetUtcNow().AddMinutes(-10));
        using var staleReq = new HttpRequestMessage(HttpMethod.Post, "/webhooks/filescan/verdict")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        staleReq.Headers.Add(WebhookHmacSigner.DefaultTimestampHeaderName, stale.Timestamp);
        staleReq.Headers.Add(WebhookHmacSigner.DefaultSignatureHeaderName, stale.Signature);
        using var staleResp = await http.SendAsync(staleReq, ct);
        staleResp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // 3. Invalid signature -> 401.
        var valid = WebhookHmacSigner.Sign(secret, json, fakeTime.GetUtcNow());
        using var badSigReq = new HttpRequestMessage(HttpMethod.Post, "/webhooks/filescan/verdict")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        badSigReq.Headers.Add(WebhookHmacSigner.DefaultTimestampHeaderName, valid.Timestamp);
        badSigReq.Headers.Add(WebhookHmacSigner.DefaultSignatureHeaderName, "sha256=0000000000000000");
        using var badSigResp = await http.SendAsync(badSigReq, ct);
        badSigResp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // 4. Oversized body (> 1024 bytes) -> 413.
        var bigJson = new string('x', 2048);
        var bigSig = WebhookHmacSigner.Sign(secret, bigJson, fakeTime.GetUtcNow());
        using var bigReq = new HttpRequestMessage(HttpMethod.Post, "/webhooks/filescan/verdict")
        {
            Content = new StringContent(bigJson, Encoding.UTF8, "application/json"),
        };
        bigReq.Headers.Add(WebhookHmacSigner.DefaultTimestampHeaderName, bigSig.Timestamp);
        bigReq.Headers.Add(WebhookHmacSigner.DefaultSignatureHeaderName, bigSig.Signature);
        using var bigResp = await http.SendAsync(bigReq, ct);
        bigResp.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);

        // 5. Valid HMAC + fresh timestamp -> 200 OK & promotes clean file.
        using var okReq = new HttpRequestMessage(HttpMethod.Post, "/webhooks/filescan/verdict")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        okReq.Headers.Add(WebhookHmacSigner.DefaultTimestampHeaderName, valid.Timestamp);
        okReq.Headers.Add(WebhookHmacSigner.DefaultSignatureHeaderName, valid.Signature);
        using var okResp = await http.SendAsync(okReq, ct);
        okResp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await store.GetAsync(job.JobId, ct))!.Status.Should().Be(UploadJobStatus.Completed);
        destination.StoredCount.Should().Be(1);
    }

    [Fact]
    public async Task FileScanVerdictConsumerWorker_CompletesValidLeasesAndDeadLettersPoisonJsonAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (sp, store, _, quarantine, destination) = BuildTestEnvironment();
        await using var _ = sp;

        var payload = Encoding.UTF8.GetBytes("broker-verdict");
        quarantine.Seed("q-broker", "v3", payload);
        var job = CreateJob(
            Guid.NewGuid(),
            UploadJobMode.CloudAsync,
            "q-broker",
            "v3",
            payload.Length,
            expectedEngineCount: 1);
        await store.CreateAsync(job, ct);

        var worker = new FileScanVerdictConsumerWorker(sp.GetRequiredService<FileScanVerdictProcessor>());

        // Poison JSON -> DeadLetter.
        var poisonLease = CreateLease("{not-valid-json", deliveryCount: 1);
        var poisonOutcome = await worker.ProcessLeaseAsync(poisonLease.Object, ct);
        poisonOutcome.Should().BeNull();
        poisonLease.Verify(l => l.DeadLetterAsync("InvalidVerdictJson", It.IsAny<string?>(), ct), Times.Once);

        // Valid ScanJobResult -> Complete & Promoted.
        var verdict = new ScanJobResult
        {
            JobId = job.JobId.ToString("D"),
            StoreName = "quarantine",
            ObjectKey = "q-broker",
            ScannedVersion = "v3",
            ScannedBytes = payload.Length,
            Verdict = FileScanVerdict.Clean,
            CompletedAtUtc = DateTimeOffset.UtcNow,
        };
        var validJson = JsonSerializer.Serialize(verdict, FileScanJsonSerializerContext.Default.ScanJobResult);
        var okLease = CreateLease(validJson, deliveryCount: 1);
        var okOutcome = await worker.ProcessLeaseAsync(okLease.Object, ct);
        okOutcome.Should().Be(VerdictProcessingOutcome.Promoted);
        okLease.Verify(l => l.CompleteAsync(ct), Times.Once);
        destination.StoredCount.Should().Be(1);
    }

    [Fact]
    public async Task
        StorageEventDirectUploadConsumerWorker_ParsesS3AndAzureEvents_PinsVersionAndEnforcesSizeLimitAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (sp, store, events, quarantine, _) = BuildTestEnvironment();
        await using var _ = sp;

        var dispatched = new List<UploadJob>();
        var dispatcher = new Mock<IAsyncScanDispatcher>(MockBehavior.Strict);
        dispatcher.Setup(d => d.DispatchAsync(It.IsAny<UploadJob>(), ct))
            .Callback<UploadJob, CancellationToken>((
                j,
                _) => dispatched.Add(j))
            .Returns(Task.CompletedTask);

        var jobOk = CreateJob(
            Guid.NewGuid(),
            UploadJobMode.DirectToCloud,
            "direct-key-1",
            null,
            1024,
            expectedEngineCount: 1);
        var jobOversized = CreateJob(
            Guid.NewGuid(),
            UploadJobMode.DirectToCloud,
            "direct-key-big",
            null,
            500,
            expectedEngineCount: 1);
        await store.CreateAsync(jobOk, ct);
        await store.CreateAsync(jobOversized, ct);

        var handler = new DefaultStorageEventDirectUploadHandler(
            sp.GetRequiredService<IUploadExecutionScopeFactory>(),
            store,
            new DefaultUploadJobDispatcherSelector([new ExternalAsyncScanDispatcherAdapter(dispatcher.Object)]),
            sp.GetRequiredService<IQuarantineCleanupService>(),
            sp.GetRequiredService<IUploadJobEventNotifier>());
        var worker = new StorageEventDirectUploadConsumerWorker(
            handler,
            options: new StorageEventDirectUploadConsumerOptions
            {
                DefaultStoreName = "quarantine",
            });

        // 1. Valid AWS S3 ObjectCreated event pins versionId and dispatches scan.
        const string s3Json = """
                              {
                                "Records": [
                                  {
                                    "eventName": "ObjectCreated:Put",
                                    "s3": {
                                      "bucket": { "name": "uploads-quarantine" },
                                      "object": { "key": "direct-key-1", "size": 1024, "eTag": "etag-1", "versionId": "s3-ver-42" }
                                    }
                                  }
                                ]
                              }
                              """;
        var s3Lease = CreateLease(s3Json, deliveryCount: 1);
        var matched = await worker.ProcessLeaseAsync(s3Lease.Object, ct);
        matched.Should().BeTrue();
        s3Lease.Verify(l => l.CompleteAsync(ct), Times.Once);
        dispatched.Should().ContainSingle();
        dispatched[0].Files[0].QuarantineReceipt.Version.Should().Be("s3-ver-42");

        // 2. Azure Event Grid BlobCreated exceeding negotiated size (500 bytes) rejects & deletes quarantine object.
        const string azureJson = """
                                 [
                                   {
                                     "id": "evt-2",
                                     "eventType": "Microsoft.Storage.BlobCreated",
                                     "subject": "/blobServices/default/containers/quarantine/blobs/direct-key-big",
                                     "data": {
                                       "url": "https://acct.blob.core.windows.net/quarantine/direct-key-big",
                                       "contentLength": 9999,
                                       "eTag": "0x8D123"
                                     }
                                   }
                                 ]
                                 """;
        var azureLease = CreateLease(azureJson, deliveryCount: 1);
        var oversizedHandled = await worker.ProcessLeaseAsync(azureLease.Object, ct);
        oversizedHandled.Should().BeTrue();
        azureLease.Verify(l => l.CompleteAsync(ct), Times.Once);
        var rejected = (await store.GetAsync(jobOversized.JobId, ct))!;
        rejected.Status.Should().Be(UploadJobStatus.Rejected);
        rejected.ErrorCode.Should().Be(nameof(UploadError.TooLarge));
        quarantine.DeletedKeys.Should().Contain("direct-key-big");
        events.Events.Select(e => e.EventType).Should().Contain(UploadEventType.UploadRejected);

        // 3. Invalid storage event payload -> dead-lettered.
        var invalidLease = CreateLease("{\"hello\":\"world\"}", deliveryCount: 1);
        var invalidHandled = await worker.ProcessLeaseAsync(invalidLease.Object, ct);
        invalidHandled.Should().BeFalse();
        invalidLease.Verify(l => l.DeadLetterAsync("InvalidStorageEvent", It.IsAny<string?>(), ct), Times.Once);
    }

    [Fact]
    public async Task MessagingUploadEventPublisher_SerializesDomainEventAndPublishesToLayer0BrokerAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        OutboundMessage? captured = null;
        var publisher = new Mock<IMessagePublisher>(MockBehavior.Strict);
        publisher.Setup(p => p.PublishAsync(It.IsAny<OutboundMessage>(), ct))
            .Callback<OutboundMessage, CancellationToken>((
                m,
                _) => captured = m)
            .Returns(Task.CompletedTask);

        var eventPublisher = new MessagingUploadEventPublisher(
            directPublisher: publisher.Object,
            options: new MessagingUploadEventPublisherOptions { SubjectPrefix = "acme.uploads" });

        var evt = new UploadDomainEvent
        {
            EventId = Guid.NewGuid(),
            EventType = UploadEventType.UploadPromoted,
            OccurredAtUtc = DateTimeOffset.UtcNow,
            JobId = Guid.NewGuid(),
            OwnerId = "alice",
            PipelineName = "default",
            TargetName = "final",
        };

        await eventPublisher.PublishAsync(evt, ct);

        captured.Should().NotBeNull();
        captured!.Subject.Should().Be("acme.uploads.uploadpromoted");
        captured.MessageId.Should().Be(evt.EventId.ToString("D"));
        captured.CorrelationId.Should().Be(evt.JobId.ToString("D"));
        captured.Headers!["upload-event-type"].Should().Be("UploadPromoted");
        var body = captured.GetBodyAsUtf8String();
        body.Should().Contain("\"eventType\":\"UploadPromoted\"");
        body.Should().Contain(evt.JobId.ToString("D"));
    }


    [Fact]
    public void DefaultVerdictEvaluator_EnforcesToctouAndMultiEngineQuorumPurely()
    {
        var evaluator = DefaultVerdictEvaluator.Instance;
        var job = CreateJob(Guid.NewGuid(), UploadJobMode.CloudAsync, "q-pure", "v-pure", 256, expectedEngineCount: 2);
        var file = job.Files[0];

        // 1. Single engine Clean -> awaiting second engine (EffectiveVerdict == null).
        var first = evaluator.Evaluate(
            job,
            file,
            new ScanJobResult
            {
                JobId = job.JobId.ToString("D"),
                StoreName = "quarantine",
                ObjectKey = "q-pure",
                ScannedVersion = "v-pure",
                ScannedBytes = 256,
                Verdict = FileScanVerdict.Clean,
                Engines = [new ScanEngineResult("clamav", FileScanVerdict.Clean, 256, "1.4", "27500", [])],
                CompletedAtUtc = DateTimeOffset.UtcNow,
            });
        first.EffectiveVerdict.Should().BeNull();
        first.MergedEngines.Should().ContainKey("clamav");

        // 2. Second engine Clean -> quorum reached (EffectiveVerdict == Clean).
        var second = evaluator.Evaluate(
            job,
            file with { EngineVerdicts = first.MergedEngines },
            new ScanJobResult
            {
                JobId = job.JobId.ToString("D"),
                StoreName = "quarantine",
                ObjectKey = "q-pure",
                ScannedVersion = "v-pure",
                ScannedBytes = 256,
                Verdict = FileScanVerdict.Clean,
                Engines = [new ScanEngineResult("yarax", FileScanVerdict.Clean, 256, "0.14", "42", [])],
                CompletedAtUtc = DateTimeOffset.UtcNow,
            });
        second.EffectiveVerdict.Should().Be(ScanVerdict.Clean);
        second.MergedEngines.Should().HaveCount(2);

        // 3. TOCTOU byte-length drift -> fail-closed Incomplete.
        var drifted = evaluator.Evaluate(
            job,
            file,
            new ScanJobResult
            {
                JobId = job.JobId.ToString("D"),
                StoreName = "quarantine",
                ObjectKey = "q-pure",
                ScannedVersion = "v-pure",
                ScannedBytes = 999,
                Verdict = FileScanVerdict.Clean,
                CompletedAtUtc = DateTimeOffset.UtcNow,
            });
        drifted.EffectiveVerdict.Should().Be(ScanVerdict.Incomplete);
        drifted.Detail.Should().Contain("TOCTOU length mismatch");
    }

    [Fact]
    public async Task FileScanVerdictConsumerWorker_WorksWithAbstractIFileScanVerdictProcessorAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var processor = new Mock<IFileScanVerdictProcessor>(MockBehavior.Strict);
        processor.Setup(p => p.ProcessVerdictAsync(It.IsAny<ScanJobResult>(), ct))
            .ReturnsAsync(VerdictProcessingOutcome.AwaitingMoreVerdicts);

        var worker = new FileScanVerdictConsumerWorker(processor.Object);
        var verdict = new ScanJobResult
        {
            JobId = Guid.NewGuid().ToString("D"),
            StoreName = "quarantine",
            ObjectKey = "obj-1",
            Verdict = FileScanVerdict.Clean,
            CompletedAtUtc = DateTimeOffset.UtcNow,
        };
        var lease = CreateLease(
            JsonSerializer.Serialize(verdict, FileScanJsonSerializerContext.Default.ScanJobResult),
            deliveryCount: 1);

        var outcome = await worker.ProcessLeaseAsync(lease.Object, ct);
        outcome.Should().Be(VerdictProcessingOutcome.AwaitingMoreVerdicts);
        lease.Verify(l => l.CompleteAsync(ct), Times.Once);
        processor.Verify(p => p.ProcessVerdictAsync(It.IsAny<ScanJobResult>(), ct), Times.Once);
    }

    [Fact]
    public async Task FileScanVerdictProcessor_NotifiesCustomIUploadProgressNotifierAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var stages = new List<UploadStage>();
        var sink = new Mock<IUploadProgress>(MockBehavior.Strict);
        sink.Setup(s => s.ReportAsync(It.IsAny<UploadProgress>(), It.IsAny<CancellationToken>()))
            .Callback<UploadProgress, CancellationToken>((
                p,
                _) => stages.Add(p.Stage))
            .Returns(ValueTask.CompletedTask);
        var notifier = new Mock<IUploadProgressNotifier>(MockBehavior.Strict);
        notifier.Setup(n => n.ForUser("alice", It.IsAny<Guid>())).Returns(sink.Object);

        var store = new InMemoryUploadJobStore();
        var quarantine = new MemoryDualStorage();
        var destination = new MemoryDualStorage();
        var payload = Encoding.UTF8.GetBytes("notifier-check");
        quarantine.Seed("q-notify", "v1", payload);

        var services = new ServiceCollection();
        services.AddSingleton<IUploadJobStore>(store);
        services.AddSingleton<IUploadProgressNotifier>(notifier.Object);
        services.AddKeyedSingleton<IUploadStorage>("quarantine", quarantine);
        services.AddKeyedSingleton<IDownloadStorage>("quarantine", quarantine);
        services.AddKeyedSingleton<IUploadStorage>("final", destination);
        services.AddFileScanVerdictProcessor();
        await using var sp = services.BuildServiceProvider();

        var job = CreateJob(
            Guid.NewGuid(),
            UploadJobMode.CloudAsync,
            "q-notify",
            "v1",
            payload.Length,
            expectedEngineCount: 1);
        await store.CreateAsync(job, ct);

        var processor = sp.GetRequiredService<IFileScanVerdictProcessor>();
        var outcome = await processor.ProcessVerdictAsync(
            new ScanJobResult
            {
                JobId = job.JobId.ToString("D"),
                StoreName = "quarantine",
                ObjectKey = "q-notify",
                ScannedVersion = "v1",
                ScannedBytes = payload.Length,
                Verdict = FileScanVerdict.Clean,
                CompletedAtUtc = DateTimeOffset.UtcNow,
            },
            ct);

        outcome.Should().Be(VerdictProcessingOutcome.Promoted);
        stages.Should().Contain(UploadStage.Promoting);
        stages.Should().Contain(UploadStage.Completed);
    }

    [Fact]
    public async Task FileScanVerdictProcessor_EmitsPerEngineScannerProgressUpdatesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var scannerEvents = new List<UploadScannerProgress>();
        var sink = new Mock<IUploadScannerProgress>(MockBehavior.Strict);
        sink.Setup(s => s.ReportAsync(It.IsAny<UploadProgress>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask);
        sink.Setup(s => s.ReportScannerAsync(It.IsAny<UploadScannerProgress>(), It.IsAny<CancellationToken>()))
            .Callback<UploadScannerProgress, CancellationToken>((p, _) => scannerEvents.Add(p))
            .Returns(ValueTask.CompletedTask);
        var notifier = new Mock<IUploadProgressNotifier>(MockBehavior.Strict);
        notifier.Setup(n => n.ForUser("alice", It.IsAny<Guid>())).Returns(sink.Object);

        var store = new InMemoryUploadJobStore();
        var quarantine = new MemoryDualStorage();
        var destination = new MemoryDualStorage();
        var payload = Encoding.UTF8.GetBytes("per-engine-progress-check");
        quarantine.Seed("q-eng", "v1", payload);

        var services = new ServiceCollection();
        services.AddSingleton<IUploadJobStore>(store);
        services.AddSingleton<IUploadProgressNotifier>(notifier.Object);
        services.AddKeyedSingleton<IUploadStorage>("quarantine", quarantine);
        services.AddKeyedSingleton<IDownloadStorage>("quarantine", quarantine);
        services.AddKeyedSingleton<IUploadStorage>("final", destination);
        services.AddFileScanVerdictProcessor();
        await using var sp = services.BuildServiceProvider();

        var job = CreateJob(
            Guid.NewGuid(),
            UploadJobMode.CloudAsync,
            "q-eng",
            "v1",
            payload.Length,
            expectedEngineCount: 2);
        await store.CreateAsync(job, ct);

        var processor = sp.GetRequiredService<IFileScanVerdictProcessor>();
        await processor.ProcessVerdictAsync(
            new ScanJobResult
            {
                JobId = job.JobId.ToString("D"),
                StoreName = "quarantine",
                ObjectKey = "q-eng",
                ScannedVersion = "v1",
                ScannedBytes = payload.Length,
                Verdict = FileScanVerdict.Clean,
                Engines = [new ScanEngineResult("clamav", FileScanVerdict.Clean, payload.Length, "1.4", "27500", [], Duration: TimeSpan.FromMilliseconds(12))],
                CompletedAtUtc = DateTimeOffset.UtcNow,
            },
            ct);

        await processor.ProcessVerdictAsync(
            new ScanJobResult
            {
                JobId = job.JobId.ToString("D"),
                StoreName = "quarantine",
                ObjectKey = "q-eng",
                ScannedVersion = "v1",
                ScannedBytes = payload.Length,
                Verdict = FileScanVerdict.Clean,
                Engines = [new ScanEngineResult("yarax", FileScanVerdict.Clean, payload.Length, "0.14", "rules-42", [], Duration: TimeSpan.FromMilliseconds(5))],
                CompletedAtUtc = DateTimeOffset.UtcNow,
            },
            ct);

        scannerEvents.Should().Contain(e =>
            e.FileNumber == 1
            && e.ScannerName == "clamav"
            && e.Status == UploadScannerStatus.Completed
            && e.Verdict == FileTransferScanVerdict.Clean
            && e.RulesOrDatabaseVersion == "27500");
        scannerEvents.Should().Contain(e =>
            e.FileNumber == 1
            && e.ScannerName == "yarax"
            && e.Status == UploadScannerStatus.Completed
            && e.Verdict == FileTransferScanVerdict.Clean
            && e.RulesOrDatabaseVersion == "rules-42");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static (
        ServiceProvider Provider,
        InMemoryUploadJobStore Store,
        RecordingEventPublisher Events,
        MemoryDualStorage Quarantine,
        MemoryDualStorage Destination) BuildTestEnvironment()
    {
        var store = new InMemoryUploadJobStore();
        var events = new RecordingEventPublisher();
        var quarantine = new MemoryDualStorage();
        var destination = new MemoryDualStorage();

        var services = new ServiceCollection();
        services.AddSingleton<IUploadJobStore>(store);
        services.AddSingleton<IUploadEventPublisher>(events);
        services.AddKeyedSingleton<IUploadStorage>("quarantine", quarantine);
        services.AddKeyedSingleton<IDownloadStorage>("quarantine", quarantine);
        services.AddKeyedSingleton<IUploadStorage>("final", destination);
        services.AddFileScanVerdictProcessor();
        return (services.BuildServiceProvider(), store, events, quarantine, destination);
    }

    private static UploadJob CreateJob(
        Guid jobId,
        UploadJobMode mode,
        string objectKey,
        string? version,
        long length,
        int expectedEngineCount) =>
        new()
        {
            JobId = jobId,
            OwnerId = "alice",
            Mode = mode,
            Status = UploadJobStatus.PendingScan,
            PipelineName = "default",
            QuarantineTargetName = "quarantine",
            DestinationTargetName = "final",
            Files =
            [
                new UploadJobFile(
                    new ValidatedUpload(
                        objectKey,
                        new IncomingUpload("files", "doc.txt"),
                        "text/plain",
                        length,
                        ".txt",
                        Sha256: "abc123"),
                    new StorageReceipt(objectKey, version)),
            ],
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            ExpectedEngineCount = expectedEngineCount,
        };

    private static Mock<IMessageLease> CreateLease(
        string body,
        int deliveryCount)
    {
        var lease = new Mock<IMessageLease>(MockBehavior.Strict);
        lease.SetupGet(l => l.DeliveryId).Returns(Guid.NewGuid().ToString("N"));
        lease.SetupGet(l => l.DeliveryCount).Returns(deliveryCount);
        lease.SetupGet(l => l.Body).Returns(Encoding.UTF8.GetBytes(body));
        lease.SetupGet(l => l.Headers).Returns(new Dictionary<string, string>(StringComparer.Ordinal));
        lease.Setup(l => l.CompleteAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        lease.Setup(l => l.AbandonAsync(It.IsAny<TimeSpan?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        lease.Setup(l => l.DeadLetterAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        lease.Setup(l => l.DisposeAsync()).Returns(ValueTask.CompletedTask);
        return lease;
    }

    private sealed class RecordingEventPublisher : IUploadEventPublisher
    {
        public ConcurrentQueue<UploadDomainEvent> Events { get; } = new();

        public ValueTask PublishAsync(
            UploadDomainEvent domainEvent,
            CancellationToken cancellationToken = default)
        {
            Events.Enqueue(domainEvent);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class MemoryDualStorage : IUploadStorage, IDownloadStorage
    {
        private readonly ConcurrentDictionary<string, (string? Version, byte[] Bytes)> _items = new(
            StringComparer.Ordinal);

        private int _storedCount;

        public int StoredCount => Volatile.Read(ref _storedCount);

        public ConcurrentBag<string> DeletedKeys { get; } = [];

        public void Seed(
            string key,
            string? version,
            byte[] bytes) => _items[key] = (version, bytes);

        public Task<StorageReceipt> StoreAsync(
            ValidatedUpload file,
            Stream content,
            CancellationToken cancellationToken)
        {
            using var ms = new MemoryStream();
            content.CopyTo(ms);
            _items[file.Key] = ("dest-v1", ms.ToArray());
            Interlocked.Increment(ref _storedCount);
            return Task.FromResult(new StorageReceipt(file.Key, "dest-v1"));
        }

        public Task DeleteAsync(
            StorageReceipt receipt,
            CancellationToken cancellationToken)
        {
            DeletedKeys.Add(receipt.Id);
            _items.TryRemove(receipt.Id, out _);
            return Task.CompletedTask;
        }

        public Task<DownloadResult> OpenReadAsync(
            DownloadRequest request,
            CancellationToken cancellationToken)
        {
            var entry = _items[request.Id];
            if (request.IfMatch is not null && !string.Equals(request.IfMatch, entry.Version, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("ETag mismatch");
            }

            return Task.FromResult(
                new DownloadResult(
                    new MemoryStream(entry.Bytes, writable: false),
                    entry.Bytes.Length,
                    "application/octet-stream",
                    entry.Version));
        }
    }
}
