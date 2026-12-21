using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Channels;
using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using AdaskoTheBeAsT.FileTransfer.Notification.SignalR;
using AdaskoTheBeAsT.FileTransfer.Notification.Sse;
using AdaskoTheBeAsT.FileTransfer.Source.Multipart;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore.IntegrationTest;

public sealed class NotificationTransportsIntegrationTests : IDisposable
{
    private const string SchemeName = UploadTestAuthentication.SchemeName;
    private const string UserHeader = UploadTestAuthentication.UserHeader;

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"upload-notif-integ-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task UploadSucceedsWithoutAnyNotificationTransportRegistered()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;

        await using var app = await StartAppAsync(
            enableSignalR: false,
            enableSse: false,
            token: token);
        var origin = new Uri(app.Urls.Should().ContainSingle().Which);
        using var http = new HttpClient { BaseAddress = origin };

        using var request = CreateUploadRequest("/uploads/sync", Guid.NewGuid(), "alice", "no-transport body\n");
        using var response = await http.SendAsync(request, token);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var batch = await response.Content.ReadFromJsonAsync<UploadBatchResult>(cancellationToken: token);
        batch!.Files.Should().ContainSingle();
    }

    [Fact]
    public async Task SseOnlyStreamsBatchFileAndCompositeStorageTargetProgress()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;

        await using var app = await StartAppAsync(
            enableSignalR: false,
            enableSse: true,
            useCompositeTarget: true,
            token: token);
        var origin = new Uri(app.Urls.Should().ContainSingle().Which);
        using var http = new HttpClient { BaseAddress = origin };

        var opId = Guid.NewGuid();
        using var sseRequest = new HttpRequestMessage(HttpMethod.Get, $"/events/uploads?operationId={opId:D}");
        sseRequest.Headers.Add(UserHeader, "alice");
        using var sseResponse = await http.SendAsync(sseRequest, HttpCompletionOption.ResponseHeadersRead, token);

        sseResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        sseResponse.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        sseResponse.Headers.GetValues("X-Accel-Buffering").Should().Contain("no");

        await using var stream = await sseResponse.Content.ReadAsStreamAsync(token);
        using var reader = new StreamReader(stream);

        // Initial heartbeat confirms subscription is active before posting upload.
        var initial = await ReadNextSseFrameAsync(reader, token);
        initial.EventType.Should().Be(UploadNotificationEventNames.Heartbeat);

        using var uploadReq = CreateUploadRequest("/uploads/sync", opId, "alice", "hello sse composite\n");
        using var uploadRes = await http.SendAsync(uploadReq, token);
        uploadRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var batchEvents = new List<UploadProgressEvent>();
        var fileEvents = new List<UploadFileProgressEvent>();
        var targetEvents = new List<UploadStorageTargetProgressEvent>();

        while (batchEvents.LastOrDefault()?.Stage != "Completed")
        {
            var frame = await ReadNextSseFrameAsync(reader, token);
            switch (frame.EventType)
            {
                case UploadNotificationEventNames.UploadProgress:
                    batchEvents.Add(JsonSerializer.Deserialize<UploadProgressEvent>(frame.Data)!);
                    break;
                case UploadNotificationEventNames.UploadFileProgress:
                    fileEvents.Add(JsonSerializer.Deserialize<UploadFileProgressEvent>(frame.Data)!);
                    break;
                case UploadNotificationEventNames.UploadStorageTargetProgress:
                    targetEvents.Add(JsonSerializer.Deserialize<UploadStorageTargetProgressEvent>(frame.Data)!);
                    break;
            }
        }

        batchEvents.Should().OnlyContain(e => e.OperationId == opId);
        batchEvents.Select(e => e.Stage).Distinct().Should().Equal(
            "Receiving",
            "CheckingMime",
            "Scanning",
            "Storing",
            "Completed");
        fileEvents.Should().NotBeEmpty();
        fileEvents.Should().OnlyContain(e => e.OperationId == opId && e.FileNumber == 1);
        targetEvents.Select(e => e.TargetName).Distinct().Should().BeEquivalentTo("primary", "secondary");
    }

    [Fact]
    public async Task SseStreamsMode2AAsyncLifecycleAcrossAcceptedScanningPromotingAndCompleted()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;

        await using var app = await StartAppAsync(
            enableSignalR: false,
            enableSse: true,
            enableAsync: true,
            token: token);
        var origin = new Uri(app.Urls.Should().ContainSingle().Which);
        using var http = new HttpClient { BaseAddress = origin };

        var opId = Guid.NewGuid();
        using var sseRequest = new HttpRequestMessage(HttpMethod.Get, $"/events/uploads?operationId={opId:D}");
        sseRequest.Headers.Add(UserHeader, "alice");
        using var sseResponse = await http.SendAsync(sseRequest, HttpCompletionOption.ResponseHeadersRead, token);
        sseResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        await using var stream = await sseResponse.Content.ReadAsStreamAsync(token);
        using var reader = new StreamReader(stream);
        (await ReadNextSseFrameAsync(reader, token)).EventType.Should().Be(UploadNotificationEventNames.Heartbeat);

        using var uploadReq = CreateUploadRequest("/uploads/async", opId, "alice", "async sse body\n");
        using var uploadRes = await http.SendAsync(uploadReq, token);
        uploadRes.StatusCode.Should().Be(HttpStatusCode.Accepted);

        var stages = new List<string>();
        while (stages.LastOrDefault() != "Completed")
        {
            var frame = await ReadNextSseFrameAsync(reader, token);
            if (frame.EventType == UploadNotificationEventNames.UploadProgress)
            {
                var ev = JsonSerializer.Deserialize<UploadProgressEvent>(frame.Data)!;
                ev.OperationId.Should().Be(opId);
                stages.Add(ev.Stage);
            }
        }

        stages.Should().ContainInOrder("PendingScan", "Scanning", "Promoting", "Completed");
    }

    [Fact]
    public async Task DualTransportFansOutIdenticalEventsToBothSignalRAndSseWithStrictUserIsolation()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;

        await using var app = await StartAppAsync(
            enableSignalR: true,
            enableSse: true,
            token: token);
        var origin = new Uri(app.Urls.Should().ContainSingle().Which);
        using var http = new HttpClient { BaseAddress = origin };

        var aliceSignalR = Channel.CreateUnbounded<UploadProgressEvent>();
        var bobSignalR = Channel.CreateUnbounded<UploadProgressEvent>();
        await using var aliceHub = new HubConnectionBuilder()
            .WithUrl(new Uri(origin, "hubs/uploads"), o => o.Headers.Add(UserHeader, "alice"))
            .Build();
        aliceHub.On<UploadProgressEvent>(
            UploadNotificationEventNames.UploadProgress,
            e => aliceSignalR.Writer.TryWrite(e));

        await using var bobHub = new HubConnectionBuilder()
            .WithUrl(new Uri(origin, "hubs/uploads"), o => o.Headers.Add(UserHeader, "bob"))
            .Build();
        bobHub.On<UploadProgressEvent>(UploadNotificationEventNames.UploadProgress, e => bobSignalR.Writer.TryWrite(e));

        await aliceHub.StartAsync(token);
        await bobHub.StartAsync(token);

        var opId = Guid.NewGuid();
        using var aliceSseReq = new HttpRequestMessage(HttpMethod.Get, $"/events/uploads?operationId={opId:D}");
        aliceSseReq.Headers.Add(UserHeader, "alice");
        using var aliceSseRes = await http.SendAsync(aliceSseReq, HttpCompletionOption.ResponseHeadersRead, token);
        aliceSseRes.StatusCode.Should().Be(HttpStatusCode.OK);
        await using var aliceStream = await aliceSseRes.Content.ReadAsStreamAsync(token);
        using var aliceReader = new StreamReader(aliceStream);
        (await ReadNextSseFrameAsync(aliceReader, token)).EventType.Should().Be(UploadNotificationEventNames.Heartbeat);

        // Bob subscribes explicitly attempting to eavesdrop on Alice's operationId.
        using var bobSseReq = new HttpRequestMessage(HttpMethod.Get, $"/events/uploads?operationId={opId:D}");
        bobSseReq.Headers.Add(UserHeader, "bob");
        using var bobSseRes = await http.SendAsync(bobSseReq, HttpCompletionOption.ResponseHeadersRead, token);
        bobSseRes.StatusCode.Should().Be(HttpStatusCode.OK);
        await using var bobStream = await bobSseRes.Content.ReadAsStreamAsync(token);
        using var bobReader = new StreamReader(bobStream);
        (await ReadNextSseFrameAsync(bobReader, token)).EventType.Should().Be(UploadNotificationEventNames.Heartbeat);

        using var uploadReq = CreateUploadRequest("/uploads/sync", opId, "alice", "dual transport payload\n");
        using var uploadRes = await http.SendAsync(uploadReq, token);
        uploadRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var sseStages = new List<string>();
        while (sseStages.LastOrDefault() != "Completed")
        {
            var frame = await ReadNextSseFrameAsync(aliceReader, token);
            if (frame.EventType == UploadNotificationEventNames.UploadProgress)
            {
                var ev = JsonSerializer.Deserialize<UploadProgressEvent>(frame.Data)!;
                ev.OperationId.Should().Be(opId);
                sseStages.Add(ev.Stage);
            }
        }

        var signalRStages = new List<string>();
        while (signalRStages.LastOrDefault() != "Completed")
        {
            var ev = await aliceSignalR.Reader.ReadAsync(token);
            ev.OperationId.Should().Be(opId);
            signalRStages.Add(ev.Stage);
        }

        sseStages.Distinct().Should().Equal("Receiving", "CheckingMime", "Scanning", "Storing", "Completed");
        signalRStages.Distinct().Should().Equal("Receiving", "CheckingMime", "Scanning", "Storing", "Completed");
        bobSignalR.Reader.TryRead(out _).Should().BeFalse();

        // Confirm Bob's SSE stream received zero events from Alice's upload.
        using var shortWait = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var bobReceivedAny = false;
        try
        {
            var bobFrame = await ReadNextSseFrameAsync(bobReader, shortWait.Token);
            if (bobFrame.EventType != UploadNotificationEventNames.Heartbeat)
            {
                bobReceivedAny = true;
            }
        }
        catch (OperationCanceledException)
        {
            // Expected timeout with no events delivered to Bob.
        }

        bobReceivedAny.Should().BeFalse();
    }

    [Fact]
    public async Task SseEndpointEnforcesAuthValidationConnectionCapsHeartbeatsAndAuthExpiration()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;

        await using var app = await StartAppAsync(
            enableSignalR: false,
            enableSse: true,
            configureSse: o =>
            {
                o.MaxConnectionsPerUser = 2;
                o.MaxTotalConnections = 10;
                o.HeartbeatInterval = TimeSpan.FromMilliseconds(100);
                o.MaxConnectionDuration = TimeSpan.FromSeconds(30);
            },
            token: token);
        var origin = new Uri(app.Urls.Should().ContainSingle().Which);
        using var http = new HttpClient { BaseAddress = origin };

        // 1. Unauthenticated -> 401
        using (var anon = await http.GetAsync("/events/uploads", token))
        {
            anon.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        // 2. Malformed operationId -> 400
        using (var badReq = new HttpRequestMessage(HttpMethod.Get, "/events/uploads?operationId=not-a-guid"))
        {
            badReq.Headers.Add(UserHeader, "alice");
            using var badRes = await http.SendAsync(badReq, token);
            badRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        // 3. Empty Guid operationId -> 400
        using (var emptyReq = new HttpRequestMessage(HttpMethod.Get, $"/events/uploads?operationId={Guid.Empty:D}"))
        {
            emptyReq.Headers.Add(UserHeader, "alice");
            using var emptyRes = await http.SendAsync(emptyReq, token);
            emptyRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        // 4. Connection cap per user (MaxConnectionsPerUser = 2) + periodic Heartbeats
        using var req1 = new HttpRequestMessage(HttpMethod.Get, "/events/uploads");
        req1.Headers.Add(UserHeader, "alice");
        using var res1 = await http.SendAsync(req1, HttpCompletionOption.ResponseHeadersRead, token);
        res1.StatusCode.Should().Be(HttpStatusCode.OK);
        await using var stream1 = await res1.Content.ReadAsStreamAsync(token);
        using var reader1 = new StreamReader(stream1);
        var hb1 = await ReadNextSseFrameAsync(reader1, token);
        hb1.EventType.Should().Be(UploadNotificationEventNames.Heartbeat);
        var hb2 = await ReadNextSseFrameAsync(reader1, token);
        hb2.EventType.Should().Be(UploadNotificationEventNames.Heartbeat);

        using var req2 = new HttpRequestMessage(HttpMethod.Get, "/events/uploads");
        req2.Headers.Add(UserHeader, "alice");
        using var res2 = await http.SendAsync(req2, HttpCompletionOption.ResponseHeadersRead, token);
        res2.StatusCode.Should().Be(HttpStatusCode.OK);

        // 3rd concurrent stream for Alice -> 429 Too Many Requests
        using (var req3 = new HttpRequestMessage(HttpMethod.Get, "/events/uploads"))
        {
            req3.Headers.Add(UserHeader, "alice");
            using var res3 = await http.SendAsync(req3, HttpCompletionOption.ResponseHeadersRead, token);
            res3.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        }

        // 5. Missing NameIdentifier claim -> 403 Forbidden
        await using var noClaimApp = await StartNoNameIdSseAppAsync(token);
        var noClaimOrigin = new Uri(noClaimApp.Urls.Should().ContainSingle().Which);
        using var noClaimHttp = new HttpClient { BaseAddress = noClaimOrigin };
        using var noClaimRes = await noClaimHttp.GetAsync("/events/uploads", token);
        noClaimRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 6. Expiring auth ticket automatically closes the SSE stream, and expired tickets return 401
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        var expiresAt = clock.GetUtcNow().AddSeconds(5);
        await using var expiringApp = await StartExpiringAuthSseAppAsync(clock, expiresAt, token);
        var expOrigin = new Uri(expiringApp.Urls.Should().ContainSingle().Which);
        using var expHttp = new HttpClient { BaseAddress = expOrigin };
        using var expRes = await expHttp.GetAsync("/events/uploads", HttpCompletionOption.ResponseHeadersRead, token);
        expRes.StatusCode.Should().Be(HttpStatusCode.OK);
        await using var expStream = await expRes.Content.ReadAsStreamAsync(token);
        using var expReader = new StreamReader(expStream);
        var first = await ReadNextSseFrameAsync(expReader, token);
        first.EventType.Should().Be(UploadNotificationEventNames.Heartbeat);

        clock.Advance(TimeSpan.FromSeconds(6));
        var tail = await expReader.ReadToEndAsync(token);
        tail.Should().BeEmpty();

        using var expiredRes = await expHttp.GetAsync("/events/uploads", token);
        expiredRes.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task SseAndSignalRStreamPerMimeDetectorAndPerScannerProgressForSyncAndMode2AAsync()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        var token = deadline.Token;

        await using var app = await StartAppAsync(
            enableSignalR: true,
            enableSse: true,
            enableAsync: true,
            useMultiDetectorAndScanner: true,
            token: token);
        var origin = new Uri(app.Urls.Should().ContainSingle().Which);
        using var http = new HttpClient { BaseAddress = origin };

        var signalRDetectors = Channel.CreateUnbounded<UploadMimeDetectorProgressEvent>();
        var signalRScanners = Channel.CreateUnbounded<UploadScannerProgressEvent>();
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(origin, "hubs/uploads"), o => o.Headers.Add(UserHeader, "alice"))
            .Build();
        hub.On<UploadMimeDetectorProgressEvent>(
            UploadNotificationEventNames.UploadMimeDetectorProgress,
            e => signalRDetectors.Writer.TryWrite(e));
        hub.On<UploadScannerProgressEvent>(
            UploadNotificationEventNames.UploadScannerProgress,
            e => signalRScanners.Writer.TryWrite(e));
        await hub.StartAsync(token);

        // 1. Synchronous upload streams per-detector and per-scanner events on both SSE and SignalR.
        var syncOpId = Guid.NewGuid();
        using (var sseReq = new HttpRequestMessage(HttpMethod.Get, $"/events/uploads?operationId={syncOpId:D}"))
        {
            sseReq.Headers.Add(UserHeader, "alice");
            using var sseRes = await http.SendAsync(sseReq, HttpCompletionOption.ResponseHeadersRead, token);
            sseRes.StatusCode.Should().Be(HttpStatusCode.OK);
            await using var sseStream = await sseRes.Content.ReadAsStreamAsync(token);
            using var sseReader = new StreamReader(sseStream);
            (await ReadNextSseFrameAsync(sseReader, token)).EventType.Should().Be(UploadNotificationEventNames.Heartbeat);

            using var uploadReq = CreateUploadRequest("/uploads/sync", syncOpId, "alice", "multi detector + scanner sync\n");
            using var uploadRes = await http.SendAsync(uploadReq, token);
            uploadRes.StatusCode.Should().Be(HttpStatusCode.OK);

            var sseDetectors = new List<UploadMimeDetectorProgressEvent>();
            var sseScanners = new List<UploadScannerProgressEvent>();
            var lastStage = string.Empty;
            while (lastStage != "Completed")
            {
                var frame = await ReadNextSseFrameAsync(sseReader, token);
                switch (frame.EventType)
                {
                    case UploadNotificationEventNames.UploadProgress:
                        lastStage = JsonSerializer.Deserialize<UploadProgressEvent>(frame.Data)!.Stage;
                        break;
                    case UploadNotificationEventNames.UploadMimeDetectorProgress:
                        sseDetectors.Add(JsonSerializer.Deserialize<UploadMimeDetectorProgressEvent>(frame.Data)!);
                        break;
                    case UploadNotificationEventNames.UploadScannerProgress:
                        sseScanners.Add(JsonSerializer.Deserialize<UploadScannerProgressEvent>(frame.Data)!);
                        break;
                }
            }

            sseDetectors.Where(d => d.Status == "Completed").Select(d => d.DetectorName)
                .Should().BeEquivalentTo("detector-alpha", "detector-beta");
            sseScanners.Where(s => s.Status == "Completed").Select(s => s.ScannerName)
                .Should().BeEquivalentTo("scanner-clamav", "scanner-yarax");
        }

        var srDetectors = new List<UploadMimeDetectorProgressEvent>();
        while (srDetectors.Count(d => d.OperationId == syncOpId && d.Status == "Completed") < 2)
        {
            srDetectors.Add(await signalRDetectors.Reader.ReadAsync(token));
        }

        var srScanners = new List<UploadScannerProgressEvent>();
        while (srScanners.Count(s => s.OperationId == syncOpId && s.Status == "Completed") < 2)
        {
            srScanners.Add(await signalRScanners.Reader.ReadAsync(token));
        }

        srDetectors.Where(d => d.OperationId == syncOpId && d.Status == "Completed").Select(d => d.DetectorName)
            .Should().BeEquivalentTo("detector-alpha", "detector-beta");
        srScanners.Where(s => s.OperationId == syncOpId && s.Status == "Completed").Select(s => s.ScannerName)
            .Should().BeEquivalentTo("scanner-clamav", "scanner-yarax");

        // 2. Mode 2A async upload streams per-detector events before 202 and per-scanner events during background scan.
        var asyncOpId = Guid.NewGuid();
        using var asyncSseReq = new HttpRequestMessage(HttpMethod.Get, $"/events/uploads?operationId={asyncOpId:D}");
        asyncSseReq.Headers.Add(UserHeader, "alice");
        using var asyncSseRes = await http.SendAsync(asyncSseReq, HttpCompletionOption.ResponseHeadersRead, token);
        asyncSseRes.StatusCode.Should().Be(HttpStatusCode.OK);
        await using var asyncSseStream = await asyncSseRes.Content.ReadAsStreamAsync(token);
        using var asyncSseReader = new StreamReader(asyncSseStream);
        (await ReadNextSseFrameAsync(asyncSseReader, token)).EventType.Should().Be(UploadNotificationEventNames.Heartbeat);

        using var asyncReq = CreateUploadRequest("/uploads/async", asyncOpId, "alice", "multi detector + scanner async\n");
        using var asyncRes = await http.SendAsync(asyncReq, token);
        asyncRes.StatusCode.Should().Be(HttpStatusCode.Accepted);

        var asyncDetectors = new List<UploadMimeDetectorProgressEvent>();
        var asyncScanners = new List<UploadScannerProgressEvent>();
        var asyncLastStage = string.Empty;
        while (asyncLastStage != "Completed")
        {
            var frame = await ReadNextSseFrameAsync(asyncSseReader, token);
            switch (frame.EventType)
            {
                case UploadNotificationEventNames.UploadProgress:
                    asyncLastStage = JsonSerializer.Deserialize<UploadProgressEvent>(frame.Data)!.Stage;
                    break;
                case UploadNotificationEventNames.UploadMimeDetectorProgress:
                    asyncDetectors.Add(JsonSerializer.Deserialize<UploadMimeDetectorProgressEvent>(frame.Data)!);
                    break;
                case UploadNotificationEventNames.UploadScannerProgress:
                    asyncScanners.Add(JsonSerializer.Deserialize<UploadScannerProgressEvent>(frame.Data)!);
                    break;
            }
        }

        asyncDetectors.Where(d => d.Status == "Completed").Select(d => d.DetectorName)
            .Should().BeEquivalentTo("detector-alpha", "detector-beta");
        asyncScanners.Where(s => s.Status == "Completed").Select(s => s.ScannerName)
            .Should().BeEquivalentTo("scanner-clamav", "scanner-yarax");
    }

    private async Task<WebApplication> StartAppAsync(
        bool enableSignalR,
        bool enableSse,
        bool enableAsync = false,
        bool useCompositeTarget = false,
        Action<SseUploadNotificationOptions>? configureSse = null,
        bool useMultiDetectorAndScanner = false,
        CancellationToken token = default)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Services.AddAuthentication(SchemeName)
            .AddScheme<AuthenticationSchemeOptions, UploadTestAuthentication>(SchemeName, null);
        builder.Services.AddAuthorizationBuilder().AddPolicy("upload", policy => policy.RequireAuthenticatedUser());

        builder.Services.AddFileTransfer(ft =>
        {
            ft.AddAspNetCoreEndpoints()
                .AddBufferedFormSource("buffered")
                .AddStreamingMultipartSource("streaming")
                .AddDefaultPipeline(p =>
                {
                    p.UseStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
                        .AllowMimeTypes("text/plain");
                    if (useMultiDetectorAndScanner)
                    {
                        p.AddMimeDetector(_ => new NamedStubMimeDetector("detector-alpha", "text/plain", ".txt"))
                            .AddMimeDetector(_ => new NamedStubMimeDetector("detector-beta", "text/plain", ".txt"))
                            .UseMimeDetectionStrategy(UploadMimeDetectionStrategy.Consensus)
                            .UseParallelMimeDetectors()
                            .AddScanner(_ => new NamedStubScanner("scanner-clamav", ScanVerdict.Clean, "db-1"))
                            .AddScanner(_ => new NamedStubScanner("scanner-yarax", ScanVerdict.Clean, "rules-1"))
                            .UseParallelScanners();
                    }
                    else
                    {
                        p.UseLibmagicMimeDetector()
                            .UseScanner(_ => new CleanScanner());
                    }
                });

            if (enableAsync)
            {
                ft.AddAsyncUploadProcessing();
                ft.AddDirectoryTarget("quarantine", Path.Combine(_root, "quarantine"));
            }

            if (useCompositeTarget)
            {
                ft.AddCompositeUploadTarget(
                    "disk",
                    c => c
                        .AddTarget("primary", _ => new DirectoryUploadStorage(Path.Combine(_root, "primary")))
                        .AddTarget("secondary", _ => new DirectoryUploadStorage(Path.Combine(_root, "secondary"))));
            }
            else
            {
                ft.AddDirectoryTarget("disk", Path.Combine(_root, "final"));
            }

            if (enableSignalR)
            {
                ft.AddSignalRUploadNotifications();
            }

            if (enableSse)
            {
                ft.AddSseUploadNotifications(configureSse);
            }
        });

        var app = builder.Build();
        app.MapValidatedUpload(
            "/uploads/sync",
            new UploadEndpointOptions
            {
                SourceName = "streaming",
                TargetName = "disk",
                AuthorizationPolicy = "upload",
            });

        if (enableAsync)
        {
            app.MapAsyncValidatedUpload(
                "/uploads/async",
                new AsyncUploadEndpointOptions
                {
                    SourceName = "streaming",
                    QuarantineTargetName = "quarantine",
                    DestinationTargetName = "disk",
                    AuthorizationPolicy = "upload",
                });
        }

        if (enableSignalR)
        {
            app.MapSignalRUploadNotifications("/hubs/uploads");
        }

        if (enableSse)
        {
            app.MapSseUploadNotifications("/events/uploads", "upload");
        }

        await app.StartAsync(token);
        return app;
    }

    private static async Task<WebApplication> StartNoNameIdSseAppAsync(CancellationToken token)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Services.AddAuthentication("NoNameId")
            .AddScheme<AuthenticationSchemeOptions, NoNameIdAuthHandler>("NoNameId", null);
        builder.Services.AddAuthorizationBuilder().AddPolicy("upload", policy => policy.RequireAuthenticatedUser());
        builder.Services.AddFileTransfer(ft => ft.AddSseUploadNotifications());
        var app = builder.Build();
        app.MapSseUploadNotifications("/events/uploads", "upload");
        await app.StartAsync(token);
        return app;
    }

    private static async Task<WebApplication> StartExpiringAuthSseAppAsync(
        TimeProvider timeProvider,
        DateTimeOffset expiresAtUtc,
        CancellationToken token)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(timeProvider);
        builder.Services.AddSingleton(new ExpiringAuthConfig(expiresAtUtc));
        builder.Services.AddAuthentication("Expiring")
            .AddScheme<AuthenticationSchemeOptions, ExpiringAuthHandler>("Expiring", null);
        builder.Services.AddAuthorizationBuilder().AddPolicy("upload", policy => policy.RequireAuthenticatedUser());
        builder.Services.AddFileTransfer(ft => ft.AddSseUploadNotifications(o => o.HeartbeatInterval = null));
        var app = builder.Build();
        app.MapSseUploadNotifications("/events/uploads", "upload");
        await app.StartAsync(token);
        return app;
    }

    private static HttpRequestMessage CreateUploadRequest(
        string path,
        Guid operationId,
        string user,
        string content)
    {
        var form = new MultipartFormDataContent();
        var part = new StringContent(content);
        part.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(part, "files", "sample.txt");
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = form };
        request.Headers.Add(UserHeader, user);
        request.Headers.Add("X-Upload-Id", operationId.ToString("D"));
        return request;
    }

    private static async Task<(string EventType, string Data)> ReadNextSseFrameAsync(
        StreamReader reader,
        CancellationToken cancellationToken)
    {
        string? eventType = null;
        var dataLines = new List<string>();
        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                throw new EndOfStreamException("SSE stream ended before next event frame.");
            }

            if (line.Length == 0)
            {
                if (dataLines.Count > 0)
                {
                    return (eventType ?? "message", string.Join('\n', dataLines));
                }

                eventType = null;
                continue;
            }

            if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                eventType = line["event:".Length..].Trim();
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                dataLines.Add(line["data:".Length..].TrimStart());
            }
        }
    }

    private sealed class CleanScanner : IUploadScanner
    {
        public long MaximumFileBytes => 64 * 1024 * 1024;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(ScanVerdict.Clean);
    }

    private sealed class NoNameIdAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "anonymous-user")], Scheme.Name);
            return Task.FromResult(
                AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    private sealed record ExpiringAuthConfig(DateTimeOffset ExpiresAtUtc);

    private sealed class ExpiringAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        ExpiringAuthConfig config) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "expiring-user")], Scheme.Name);
            var props = new AuthenticationProperties
            {
                ExpiresUtc = config.ExpiresAtUtc,
            };
            return Task.FromResult(
                AuthenticateResult.Success(
                    new AuthenticationTicket(new ClaimsPrincipal(identity), props, Scheme.Name)));
        }
    }
}
