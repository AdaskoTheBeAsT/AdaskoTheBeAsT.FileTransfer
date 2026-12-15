using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using AdaskoTheBeAsT.FileTransfer.Source.Multipart;
using AdaskoTheBeAsT.Storage.Abstractions;
using AwesomeAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;
using static AdaskoTheBeAsT.FileTransfer.AspNetCore.IntegrationTest.UploadTestAuthentication;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore.IntegrationTest;

public sealed class AsyncUploadEndpointsIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "uploads-async-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Mode2A_CleanUpload_Returns202_WorkerPromotesToDestination_AndEnforcesOwnerIdorAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var events = new RecordingEventPublisher();
        var builder = CreateTestBuilder();

        builder.Services.AddSingleton<IUploadEventPublisher>(events);
        builder.Services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddAsyncUploadProcessing(o => o.MaxConcurrentWorkers = 1)
            .AddStaging("shared", new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
            .AddBufferedFormSource("buffered")
            .AddPipeline(
                "text",
                p => p
                    .UseStaging("shared")
                    .AllowMimeTypes("text/plain")
                    .UseLibmagicMimeDetector()
                    .UseScanner(_ => new FixedVerdictScanner(ScanVerdict.Clean)))
            .AddDirectoryTarget("quarantine", Path.Combine(_root, "quarantine"))
            .AddDirectoryTarget("final", Path.Combine(_root, "final")));

        await using var app = builder.Build();
        app.MapAsyncValidatedUpload(
            "/uploads/async",
            o =>
            {
                o.SourceName = "buffered";
                o.PipelineName = "text";
                o.QuarantineTargetName = "quarantine";
                o.DestinationTargetName = "final";
                o.AuthorizationPolicy = "upload";
            });
        app.MapUploadStatus("/uploads/status/{jobId}", "upload");
        await app.StartAsync(ct);

        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var uploadId = Guid.NewGuid();
        using var req = CreateUploadRequest("/uploads/async", uploadId, "alice", "clean async payload\n");
        using var resp = await http.SendAsync(req, ct);

        resp.StatusCode.Should().Be(HttpStatusCode.Accepted);
        resp.Headers.Location.Should().NotBeNull();
        resp.Headers.Location!.ToString().Should().Be($"/uploads/status/{uploadId:D}");

        var accepted = (await resp.Content.ReadFromJsonAsync<AsyncUploadAcceptedResponse>(cancellationToken: ct))!;
        accepted.JobId.Should().Be(uploadId);
        accepted.Status.Should().Be(nameof(UploadJobStatus.PendingScan));
        accepted.Files.Should().ContainSingle();
        accepted.Files[0].Sha256.Should().NotBeNullOrWhiteSpace();

        // Poll until the Mode 2A worker completes scanning and promotion.
        var finalStatus = await PollUntilTerminalAsync(http, $"/uploads/status/{uploadId:D}", "alice", ct);
        finalStatus.Status.Should().Be(nameof(UploadJobStatus.Completed));
        finalStatus.Files.Should().ContainSingle();
        finalStatus.Files[0].Verdict.Should().Be(nameof(ScanVerdict.Clean));
        finalStatus.Files[0].DestinationId.Should().NotBeNullOrWhiteSpace();

        // Destination has the promoted file; quarantine is cleaned up.
        var finalFile = Directory.EnumerateFiles(Path.Combine(_root, "final")).Should().ContainSingle().Which;
        (await File.ReadAllTextAsync(finalFile, ct)).Should().Be("clean async payload\n");
        Directory.EnumerateFiles(Path.Combine(_root, "quarantine")).Should().BeEmpty();

        // Strict IDOR protection: bob gets 404 on alice's job.
        using var bobReq = new HttpRequestMessage(HttpMethod.Get, $"/uploads/status/{uploadId:D}");
        bobReq.Headers.Add(UserHeader, "bob");
        using var bobResp = await http.SendAsync(bobReq, ct);
        bobResp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Domain events published in strict causal order.
        await events.WaitForEventAsync(UploadEventType.UploadPromoted, ct);
        events.Events.Select(e => e.EventType).Should().ContainInOrder(
            UploadEventType.UploadAccepted,
            UploadEventType.ScanCompleted,
            UploadEventType.UploadPromoted);
    }

    [Fact]
    public async Task Mode2A_InfectedUpload_MarksJobRejected_DeletesQuarantine_AndDoesNotTouchFinalAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var events = new RecordingEventPublisher();
        var builder = CreateTestBuilder();

        builder.Services.AddSingleton<IUploadEventPublisher>(events);
        builder.Services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddAsyncUploadProcessing(o => o.MaxConcurrentWorkers = 1)
            .AddStaging("shared", new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
            .AddBufferedFormSource("buffered")
            .AddPipeline(
                "text",
                p => p
                    .UseStaging("shared")
                    .AllowMimeTypes("text/plain")
                    .UseLibmagicMimeDetector()
                    .UseScanner(_ => new FixedVerdictScanner(ScanVerdict.Infected)))
            .AddDirectoryTarget("quarantine", Path.Combine(_root, "quarantine"))
            .AddDirectoryTarget("final", Path.Combine(_root, "final")));

        await using var app = builder.Build();
        app.MapAsyncValidatedUpload(
            "/uploads/async",
            o =>
            {
                o.SourceName = "buffered";
                o.PipelineName = "text";
                o.QuarantineTargetName = "quarantine";
                o.DestinationTargetName = "final";
                o.AuthorizationPolicy = "upload";
            });
        app.MapUploadStatus("/uploads/status/{jobId}", "upload");
        await app.StartAsync(ct);

        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var uploadId = Guid.NewGuid();
        using var req = CreateUploadRequest("/uploads/async", uploadId, "alice", "suspicious text\n");
        using var resp = await http.SendAsync(req, ct);
        resp.StatusCode.Should().Be(HttpStatusCode.Accepted);

        var finalStatus = await PollUntilTerminalAsync(http, $"/uploads/status/{uploadId:D}", "alice", ct);
        finalStatus.Status.Should().Be(nameof(UploadJobStatus.Rejected));
        finalStatus.ErrorCode.Should().Be(nameof(UploadError.Malware));
        Directory.EnumerateFiles(Path.Combine(_root, "quarantine")).Should().BeEmpty();
        Directory.Exists(Path.Combine(_root, "final"))
            .Should()
            .BeFalse();
        await events.WaitForEventAsync(UploadEventType.UploadRejected, ct);
        events.Events.Select(e => e.EventType).Should().ContainInOrder(
            UploadEventType.UploadAccepted,
            UploadEventType.UploadRejected);
    }

    [Fact]
    public async Task MapUploadCancel_CancelsPendingJob_DeletesQuarantine_AndBlocksOtherUsersAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = CreateTestBuilder();

        builder.Services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddAsyncUploadProcessing(o => o.MaxConcurrentWorkers = 1)
            .AddStaging("shared", new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
            .AddBufferedFormSource("buffered")
            .AddPipeline(
                "text",
                p => p
                    .UseStaging("shared")
                    .AllowMimeTypes("text/plain")
                    .UseLibmagicMimeDetector()
                    .UseScanner(_ => new BlockingScanner(gate.Task)))
            .AddDirectoryTarget("quarantine", Path.Combine(_root, "quarantine"))
            .AddDirectoryTarget("final", Path.Combine(_root, "final")));

        await using var app = builder.Build();
        app.MapAsyncValidatedUpload(
            "/uploads/async",
            o =>
            {
                o.SourceName = "buffered";
                o.PipelineName = "text";
                o.QuarantineTargetName = "quarantine";
                o.DestinationTargetName = "final";
                o.AuthorizationPolicy = "upload";
            });
        app.MapUploadStatus("/uploads/status/{jobId}", "upload");
        app.MapUploadCancel("/uploads/cancel/{jobId}", "upload");
        await app.StartAsync(ct);

        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var uploadId = Guid.NewGuid();
        using var req = CreateUploadRequest("/uploads/async", uploadId, "alice", "cancel me\n");
        using var resp = await http.SendAsync(req, ct);
        resp.StatusCode.Should().Be(HttpStatusCode.Accepted);

        // Bob cannot cancel Alice's job.
        using var bobCancel = new HttpRequestMessage(HttpMethod.Delete, $"/uploads/cancel/{uploadId:D}");
        bobCancel.Headers.Add(UserHeader, "bob");
        using var bobResp = await http.SendAsync(bobCancel, ct);
        bobResp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Alice cancels her own job.
        using var aliceCancel = new HttpRequestMessage(HttpMethod.Delete, $"/uploads/cancel/{uploadId:D}");
        aliceCancel.Headers.Add(UserHeader, "alice");
        using var aliceResp = await http.SendAsync(aliceCancel, ct);
        aliceResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var canceled = (await aliceResp.Content.ReadFromJsonAsync<UploadJobStatusResponse>(cancellationToken: ct))!;
        canceled.Status.Should().Be(nameof(UploadJobStatus.Canceled));

        // Canceling again returns 409 Conflict.
        using var secondCancel = new HttpRequestMessage(HttpMethod.Delete, $"/uploads/cancel/{uploadId:D}");
        secondCancel.Headers.Add(UserHeader, "alice");
        using var secondResp = await http.SendAsync(secondCancel, ct);
        secondResp.StatusCode.Should().Be(HttpStatusCode.Conflict);

        gate.TrySetResult();
    }

    [Fact]
    public async Task MapHybridValidatedUpload_RoutesSmallRequestsSync200_AndLargeRequestsAsync202Async()
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = CreateTestBuilder();

        builder.Services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddAsyncUploadProcessing(o => o.MaxConcurrentWorkers = 1)
            .AddStaging("shared", new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
            .AddBufferedFormSource("buffered")
            .AddPipeline(
                "text",
                p => p
                    .UseStaging("shared")
                    .AllowMimeTypes("text/plain")
                    .UseLibmagicMimeDetector()
                    .UseScanner(_ => new FixedVerdictScanner(ScanVerdict.Clean)))
            .AddDirectoryTarget("quarantine", Path.Combine(_root, "quarantine"))
            .AddDirectoryTarget("final", Path.Combine(_root, "final")));

        await using var app = builder.Build();
        app.MapHybridValidatedUpload(
            "/uploads/hybrid",
            o =>
            {
                o.SourceName = "buffered";
                o.PipelineName = "text";
                o.QuarantineTargetName = "quarantine";
                o.DestinationTargetName = "final";
                o.AuthorizationPolicy = "upload";
                o.HybridSyncThresholdBytes = 512;
            });
        app.MapUploadStatus("/uploads/status/{jobId}", "upload");
        await app.StartAsync(ct);

        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        // Small request -> Mode 1 Sync (200 OK).
        using var smallReq = CreateUploadRequest("/uploads/hybrid", Guid.NewGuid(), "alice", "tiny\n");
        using var smallResp = await http.SendAsync(smallReq, ct);
        smallResp.StatusCode.Should().Be(HttpStatusCode.OK);
        smallResp.Headers.GetValues(AsyncUploadEndpoints.ExecutionModeHeaderName).Should().Equal("Sync");

        // Larger request (> 512 bytes) -> Mode 2A Async (202 Accepted).
        var largeId = Guid.NewGuid();
        using var largeReq = CreateUploadRequest("/uploads/hybrid", largeId, "alice", new string('A', 2048) + "\n");
        using var largeResp = await http.SendAsync(largeReq, ct);
        largeResp.StatusCode.Should().Be(HttpStatusCode.Accepted);
        largeResp.Headers.GetValues(AsyncUploadEndpoints.ExecutionModeHeaderName).Should().Equal("Async");

        var terminal = await PollUntilTerminalAsync(http, $"/uploads/status/{largeId:D}", "alice", ct);
        terminal.Status.Should().Be(nameof(UploadJobStatus.Completed));
    }

    [Fact]
    public async Task Mode3_DirectUploadNegotiation_Complete_AndQuarantineReaperWorkEndToEndAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero));
        var events = new RecordingEventPublisher();
        var dispatchedJobs = new ConcurrentBag<UploadJob>();

        var presignedMock = new Mock<IPresignedUploadStorage>(MockBehavior.Strict);
        presignedMock.SetupGet(p => p.StoreName).Returns("quarantine");
        presignedMock.Setup(p => p.CreatePresignedUploadAsync(
                It.IsAny<PresignedUploadRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                PresignedUploadRequest req,
                CancellationToken _) => new PresignedUploadTarget(
                UploadUri: new Uri($"https://storage.example.test/quarantine/{req.ObjectKey}?sig=abc"),
                HttpMethod: "PUT",
                ExpiresAtUtc: fakeTime.GetUtcNow().Add(req.ExpiresIn),
                RequiredHeaders: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["Content-Type"] = req.ContentType ?? "application/octet-stream"
                }));

        var dispatcherMock = new Mock<IAsyncScanDispatcher>(MockBehavior.Strict);
        dispatcherMock.Setup(d => d.DispatchAsync(It.IsAny<UploadJob>(), It.IsAny<CancellationToken>()))
            .Callback<UploadJob, CancellationToken>((
                job,
                _) => dispatchedJobs.Add(job))
            .Returns(Task.CompletedTask);

        var builder = CreateTestBuilder();
        builder.Services.AddSingleton<TimeProvider>(fakeTime);
        builder.Services.AddSingleton<IUploadEventPublisher>(events);
        builder.Services.AddSingleton(dispatcherMock.Object);
        builder.Services.AddKeyedSingleton("quarantine", presignedMock.Object);
        builder.Services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddAsyncUploadProcessing(o => o.QuarantineReaperInterval = TimeSpan.FromHours(1))
            .AddDirectoryTarget("quarantine", Path.Combine(_root, "quarantine"))
            .AddDirectoryTarget("final", Path.Combine(_root, "final")));

        await using var app = builder.Build();
        app.MapDirectUploadNegotiation(
            "/uploads/direct/negotiate",
            o =>
            {
                o.QuarantineTargetName = "quarantine";
                o.DestinationTargetName = "final";
                o.AuthorizationPolicy = "upload";
                o.AllowedMimeTypes = ["application/pdf"];
                o.MaxFileBytes = 1024 * 1024;
                o.QuarantineTimeToLive = TimeSpan.FromMinutes(30);
            });
        app.MapDirectUploadComplete("/uploads/direct/{jobId}/complete", "upload");
        app.MapUploadStatus("/uploads/status/{jobId}", "upload");
        await app.StartAsync(ct);

        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        // Disallowed MIME type -> 415.
        using var badMimeReq = new HttpRequestMessage(HttpMethod.Post, "/uploads/direct/negotiate")
        {
            Content = JsonContent.Create(new DirectUploadNegotiateRequest("evil.exe", "application/x-msdownload", 100)),
        };
        badMimeReq.Headers.Add(UserHeader, "alice");
        using var badMimeResp = await http.SendAsync(badMimeReq, ct);
        badMimeResp.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);

        // Allowed negotiation -> 201 Created.
        using var negReq = new HttpRequestMessage(HttpMethod.Post, "/uploads/direct/negotiate")
        {
            Content = JsonContent.Create(
                new DirectUploadNegotiateRequest("report.pdf", "application/pdf", 2048, "deadbeef")),
        };
        negReq.Headers.Add(UserHeader, "alice");
        using var negResp = await http.SendAsync(negReq, ct);
        negResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var negBody = (await negResp.Content.ReadFromJsonAsync<DirectUploadNegotiateResponse>(cancellationToken: ct))!;
        negBody.UploadUri.ToString().Should().Contain(negBody.ObjectKey);
        negBody.HttpMethod.Should().Be("PUT");

        // Complete notifies dispatcher with pinned version.
        using var completeReq = new HttpRequestMessage(HttpMethod.Post, $"/uploads/direct/{negBody.JobId:D}/complete")
        {
            Content = JsonContent.Create(new DirectUploadCompleteRequest(Version: "s3-ver-99", Length: 2048)),
        };
        completeReq.Headers.Add(UserHeader, "alice");
        using var completeResp = await http.SendAsync(completeReq, ct);
        completeResp.StatusCode.Should().Be(HttpStatusCode.Accepted);
        dispatchedJobs.Should().ContainSingle();
        dispatchedJobs.Single().Files[0].QuarantineReceipt.Version.Should().Be("s3-ver-99");

        // Advance FakeTimeProvider past TTL and invoke QuarantineReaperHostedService.SweepOnceAsync.
        fakeTime.Advance(TimeSpan.FromMinutes(31));
        var reaper = app.Services.GetRequiredService<QuarantineReaperHostedService>();
        var reaped = await reaper.SweepOnceAsync(ct);
        reaped.Should().Be(1);

        using var statusReq = new HttpRequestMessage(HttpMethod.Get, $"/uploads/status/{negBody.JobId:D}");
        statusReq.Headers.Add(UserHeader, "alice");
        using var statusResp = await http.SendAsync(statusReq, ct);
        var expiredStatus =
            (await statusResp.Content.ReadFromJsonAsync<UploadJobStatusResponse>(cancellationToken: ct))!;
        expiredStatus.Status.Should().Be(nameof(UploadJobStatus.Expired));
        events.Events.Select(e => e.EventType).Should().Contain(UploadEventType.QuarantineExpired);
    }


    [Fact]
    public async Task MapAsyncValidatedUpload_ReportsLifecycleStagesToCustomProgressNotifierAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var quarantineDir = Path.Combine(_root, "q-notifier");
        var finalDir = Path.Combine(_root, "f-notifier");
        Directory.CreateDirectory(quarantineDir);
        Directory.CreateDirectory(finalDir);

        var progressNotifier = new RecordingProgressNotifier();
        var builder = CreateTestBuilder();
        builder.Services.AddSingleton<IUploadProgressNotifier>(progressNotifier);
        builder.Services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddAsyncUploadProcessing(o => o.MaxConcurrentWorkers = 1)
            .AddStaging("shared", new UploadStagingOptions { Directory = Path.Combine(_root, "staging-notifier") })
            .AddBufferedFormSource("buffered")
            .AddDirectoryTarget("quarantine", quarantineDir)
            .AddDirectoryTarget("final", finalDir)
            .AddPipeline(
                "default",
                p => p
                    .UseStaging("shared")
                    .AllowMimeTypes("text/plain")
                    .UseLibmagicMimeDetector()
                    .UseScanner(_ => new FixedVerdictScanner(ScanVerdict.Clean))));

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapAsyncValidatedUpload(
            "/uploads/async",
            o =>
            {
                o.SourceName = "buffered";
                o.QuarantineTargetName = "quarantine";
                o.DestinationTargetName = "final";
                o.AuthorizationPolicy = "upload";
            });
        app.MapUploadStatus("/uploads/status/{jobId}", "upload");

        await app.StartAsync(ct);
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        var uploadId = Guid.NewGuid();
        using var req = CreateUploadRequest("/uploads/async", uploadId, "alice", "hello progress notifier");
        using var resp = await http.SendAsync(req, ct);
        resp.StatusCode.Should().Be(HttpStatusCode.Accepted);

        var finalStatus = await PollUntilTerminalAsync(http, $"/uploads/status/{uploadId:D}", "alice", ct);
        finalStatus.Status.Should().Be(nameof(UploadJobStatus.Completed));

        await progressNotifier.WaitForStageAsync(UploadStage.Completed, ct);
        var stages = progressNotifier.Stages.ToArray();
        stages.Should().ContainInOrder(
            UploadStage.Receiving,
            UploadStage.CheckingMime,
            UploadStage.Storing,
            UploadStage.PendingScan,
            UploadStage.Scanning,
            UploadStage.Promoting,
            UploadStage.Completed);

        await app.StopAsync(ct);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static WebApplicationBuilder CreateTestBuilder()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication(SchemeName)
            .AddScheme<AuthenticationSchemeOptions, UploadTestAuthentication>(SchemeName, _ => { });
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy("upload", p => p.RequireAuthenticatedUser());
        return builder;
    }

    private static HttpRequestMessage CreateUploadRequest(
        string url,
        Guid uploadId,
        string user,
        string body)
    {
        var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        part.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        content.Add(part, "files", "sample.txt");

        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        request.Headers.Add(UserHeader, user);
        request.Headers.Add("X-Upload-Id", uploadId.ToString("D"));
        return request;
    }

    private static async Task<UploadJobStatusResponse> PollUntilTerminalAsync(
        HttpClient http,
        string statusUrl,
        string user,
        CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, statusUrl);
            req.Headers.Add(UserHeader, user);
            using var resp = await http.SendAsync(req, ct);
            resp.StatusCode.Should().Be(HttpStatusCode.OK);
            var status = (await resp.Content.ReadFromJsonAsync<UploadJobStatusResponse>(cancellationToken: ct))!;
            if (status.Status is nameof(UploadJobStatus.Completed)
                or nameof(UploadJobStatus.Rejected)
                or nameof(UploadJobStatus.Failed)
                or nameof(UploadJobStatus.Canceled)
                or nameof(UploadJobStatus.Expired))
            {
                return status;
            }

            await Task.Delay(25, ct);
        }

        throw new TimeoutException($"Upload job at '{statusUrl}' did not reach a terminal state in time.");
    }

    private sealed class FixedVerdictScanner(ScanVerdict verdict) : IUploadScanner
    {
        public long MaximumFileBytes => 10L * 1024 * 1024;

        public Task<ScanVerdict> ScanAsync(
            Stream content,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(verdict);
    }

    private sealed class BlockingScanner(Task gate) : IUploadScanner
    {
        public long MaximumFileBytes => 10L * 1024 * 1024;

        public async Task<ScanVerdict> ScanAsync(
            Stream content,
            long length,
            CancellationToken cancellationToken)
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            return ScanVerdict.Clean;
        }
    }

    private sealed class RecordingEventPublisher : IUploadEventPublisher
    {
        private readonly Lock _gate = new();
        private readonly List<TaskCompletionSource> _waiters = [];

        public ConcurrentQueue<UploadDomainEvent> Events { get; } = new();

        public ValueTask PublishAsync(
            UploadDomainEvent domainEvent,
            CancellationToken cancellationToken = default)
        {
            Events.Enqueue(domainEvent);
            SignalWaiters();
            return ValueTask.CompletedTask;
        }

        public async Task WaitForEventAsync(
            UploadEventType eventType,
            CancellationToken cancellationToken)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

            while (true)
            {
                Task waitTask;
                lock (_gate)
                {
                    if (Events.Any(e => e.EventType == eventType))
                    {
                        return;
                    }

                    var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _waiters.Add(tcs);
                    waitTask = tcs.Task;
                }

                await waitTask.WaitAsync(timeoutCts.Token);
            }
        }

        private void SignalWaiters()
        {
            List<TaskCompletionSource>? toNotify = null;
            lock (_gate)
            {
                if (_waiters.Count > 0)
                {
                    toNotify = [.. _waiters];
                    _waiters.Clear();
                }
            }

            if (toNotify is not null)
            {
                for (var i = 0; i < toNotify.Count; i++)
                {
                    toNotify[i].TrySetResult();
                }
            }
        }
    }

    private sealed class RecordingProgressNotifier : IUploadProgressNotifier
    {
        private readonly Lock _gate = new();
        private readonly List<TaskCompletionSource> _waiters = [];

        public ConcurrentQueue<UploadStage> Stages { get; } = new();

        public IUploadProgress ForUser(
            string userId,
            Guid operationId) => new Sink(this);

        public async Task WaitForStageAsync(
            UploadStage stage,
            CancellationToken cancellationToken)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

            while (true)
            {
                Task waitTask;
                lock (_gate)
                {
                    if (Stages.Contains(stage))
                    {
                        return;
                    }

                    var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _waiters.Add(tcs);
                    waitTask = tcs.Task;
                }

                await waitTask.WaitAsync(timeoutCts.Token);
            }
        }

        private void Record(UploadStage stage)
        {
            Stages.Enqueue(stage);
            List<TaskCompletionSource>? toNotify = null;
            lock (_gate)
            {
                if (_waiters.Count > 0)
                {
                    toNotify = [.. _waiters];
                    _waiters.Clear();
                }
            }

            if (toNotify is not null)
            {
                for (var i = 0; i < toNotify.Count; i++)
                {
                    toNotify[i].TrySetResult();
                }
            }
        }

        private sealed class Sink(RecordingProgressNotifier owner) : IUploadProgress
        {
            public ValueTask ReportAsync(
                UploadProgress progress,
                CancellationToken cancellationToken)
            {
                owner.Record(progress.Stage);
                return ValueTask.CompletedTask;
            }
        }
    }
}
