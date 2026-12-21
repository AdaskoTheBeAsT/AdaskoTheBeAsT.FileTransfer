using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AdaskoTheBeAsT.FileTransfer;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;

namespace UploadApi.IntegrationTest;

public sealed class UploadApiAsyncAndHybridTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "uploadapi-async-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task AsyncUpload_Accepts202_ScansAndPromotesCleanFile_AndEnforcesOwnerIdorAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = CreateFactory(new FakeDetailedCleanScanner());
        using var ownerClient = await CreateAuthenticatedClientAsync(factory, ct);
        using var otherUserClient = await CreateAuthenticatedClientAsync(factory, ct);

        using var form = CreateTextMultipart("hello-async.txt", "Async Mode 2A clean payload");
        using var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/uploads/async") { Content = form };
        uploadReq.Headers.Add("X-Upload-Id", Guid.NewGuid().ToString("D"));

        using var uploadRes = await ownerClient.SendAsync(uploadReq, ct);
        uploadRes.StatusCode.Should().Be(HttpStatusCode.Accepted);
        uploadRes.Headers.Location.Should().NotBeNull();
        uploadRes.Headers.CacheControl.Should().NotBeNull();
        uploadRes.Headers.CacheControl.NoStore.Should().BeTrue();

        var acceptedJson = await uploadRes.Content.ReadAsStringAsync(ct);
        using var acceptedDoc = JsonDocument.Parse(acceptedJson);
        var jobId = acceptedDoc.RootElement.GetProperty("jobId").GetGuid();
        var statusUrl = acceptedDoc.RootElement.GetProperty("statusUrl").GetString()!;
        statusUrl.Should().Be($"/uploads/status/{jobId:D}");

        // Another authenticated user must not see or cancel this job (strict 404 IDOR defense).
        using (var idorStatusRes = await otherUserClient.GetAsync(statusUrl, ct))
        {
            idorStatusRes.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        using (var idorCancelRes = await otherUserClient.DeleteAsync($"/uploads/{jobId:D}/cancel", ct))
        {
            idorCancelRes.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        var terminalDoc = await PollUntilTerminalAsync(ownerClient, statusUrl, ct);
        using (terminalDoc)
        {
            terminalDoc.RootElement.GetProperty("status").GetString().Should().Be("Completed");
            var file = terminalDoc.RootElement.GetProperty("files")[0];
            file.GetProperty("verdict").GetString().Should().Be("Clean");
            file.GetProperty("destinationId").GetString().Should().NotBeNullOrWhiteSpace();
            file.GetProperty("scannerDetail").GetString().Should().Contain("stub-engine=Clean");
        }

        var finalFiles = Directory.GetFiles(Path.Combine(_tempRoot, "final"));
        finalFiles.Should().ContainSingle();
        var quarantineFiles = Directory.GetFiles(Path.Combine(_tempRoot, "quarantine"));
        quarantineFiles.Should().BeEmpty();
    }

    [Fact]
    public async Task AsyncUpload_RejectsInfectedFile_CleansQuarantine_AndNeverPromotesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = CreateFactory(new FakeDetailedInfectedScanner());
        using var client = await CreateAuthenticatedClientAsync(factory, ct);

        using var form = CreateTextMultipart("infected.txt", "Suspicious test content");
        using var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/uploads/async") { Content = form };
        uploadReq.Headers.Add("X-Upload-Id", Guid.NewGuid().ToString("D"));

        using var uploadRes = await client.SendAsync(uploadReq, ct);
        uploadRes.StatusCode.Should().Be(HttpStatusCode.Accepted);

        var acceptedJson = await uploadRes.Content.ReadAsStringAsync(ct);
        using var acceptedDoc = JsonDocument.Parse(acceptedJson);
        var statusUrl = acceptedDoc.RootElement.GetProperty("statusUrl").GetString()!;

        using var terminalDoc = await PollUntilTerminalAsync(client, statusUrl, ct);
        terminalDoc.RootElement.GetProperty("status").GetString().Should().Be("Rejected");
        var file = terminalDoc.RootElement.GetProperty("files")[0];
        file.GetProperty("verdict").GetString().Should().Be("Infected");
        file.GetProperty("scannerDetail").GetString().Should().Contain("Rule_TestInfected");

        var finalDir = Path.Combine(_tempRoot, "final");
        if (Directory.Exists(finalDir))
        {
            Directory.GetFiles(finalDir).Should().BeEmpty();
        }

        var quarantineDir = Path.Combine(_tempRoot, "quarantine");
        if (Directory.Exists(quarantineDir))
        {
            Directory.GetFiles(quarantineDir).Should().BeEmpty();
        }
    }

    [Fact]
    public async Task AsyncUpload_CancelEndpointInterruptsInFlightJobAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var started = new ManualResetEventSlim(false);
        using var factory = CreateFactory(new BlockingScanner(started));
        using var client = await CreateAuthenticatedClientAsync(factory, ct);

        using var form = CreateTextMultipart("slow.txt", "Slow scan content");
        using var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/uploads/async") { Content = form };
        uploadReq.Headers.Add("X-Upload-Id", Guid.NewGuid().ToString("D"));

        using var uploadRes = await client.SendAsync(uploadReq, ct);
        uploadRes.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var acceptedJson = await uploadRes.Content.ReadAsStringAsync(ct);
        using var acceptedDoc = JsonDocument.Parse(acceptedJson);
        var jobId = acceptedDoc.RootElement.GetProperty("jobId").GetGuid();

        started.Wait(TimeSpan.FromSeconds(10), ct).Should().BeTrue();

        using var cancelRes = await client.DeleteAsync($"/uploads/{jobId:D}/cancel", ct);
        cancelRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var cancelBody = await cancelRes.Content.ReadAsStringAsync(ct);
        using var cancelDoc = JsonDocument.Parse(cancelBody);
        cancelDoc.RootElement.GetProperty("status").GetString().Should().Be("Canceled");

        var finalDir = Path.Combine(_tempRoot, "final");
        if (Directory.Exists(finalDir))
        {
            Directory.GetFiles(finalDir).Should().BeEmpty();
        }
    }

    [Fact]
    public async Task HybridUpload_RoutesSmallPayloadSynchronouslyAndLargePayloadAsynchronouslyAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = CreateFactory(
            new FakeDetailedCleanScanner(),
            extraConfig: new Dictionary<string, string?>
            {
                ["Uploads:HybridSyncThresholdBytes"] = "1024",
            });
        using var client = await CreateAuthenticatedClientAsync(factory, ct);

        // Small request <= 1024 bytes -> 200 OK (Sync)
        using (var smallForm = CreateTextMultipart("small.txt", "tiny"))
        {
            using var smallReq = new HttpRequestMessage(HttpMethod.Post, "/uploads/hybrid") { Content = smallForm };
            smallReq.Headers.Add("X-Upload-Id", Guid.NewGuid().ToString("D"));

            using var smallRes = await client.SendAsync(smallReq, ct);
            smallRes.StatusCode.Should().Be(HttpStatusCode.OK);
            smallRes.Headers.GetValues("X-Upload-Execution-Mode").Should().ContainSingle("Sync");
        }

        // Large request > 1024 bytes -> 202 Accepted (Async)
        using (var largeForm = CreateTextMultipart("large.txt", new string('B', 4096)))
        {
            using var largeReq = new HttpRequestMessage(HttpMethod.Post, "/uploads/hybrid") { Content = largeForm };
            largeReq.Headers.Add("X-Upload-Id", Guid.NewGuid().ToString("D"));

            using var largeRes = await client.SendAsync(largeReq, ct);
            largeRes.StatusCode.Should().Be(HttpStatusCode.Accepted);
            largeRes.Headers.GetValues("X-Upload-Execution-Mode").Should().ContainSingle("Async");

            var acceptedJson = await largeRes.Content.ReadAsStringAsync(ct);
            using var acceptedDoc = JsonDocument.Parse(acceptedJson);
            var statusUrl = acceptedDoc.RootElement.GetProperty("statusUrl").GetString()!;

            using var terminalDoc = await PollUntilTerminalAsync(client, statusUrl, ct);
            terminalDoc.RootElement.GetProperty("status").GetString().Should().Be("Completed");
        }
    }

    [Fact]
    public async Task Notifications_StreamUploadProgressSimultaneouslyOverSseAndSignalRAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = CreateFactory(new FakeDetailedCleanScanner());

        // Unauthenticated SSE request must fail with 401 Unauthorized.
        using (var anonymousClient = factory.CreateClient(
                   new WebApplicationFactoryClientOptions
                   {
                       BaseAddress = new Uri("http://localhost"),
                       AllowAutoRedirect = false,
                   }))
        {
            using var unauthRes = await anonymousClient.GetAsync("/events/uploads", ct);
            unauthRes.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        var (client, cookieHeader) = await CreateAuthenticatedClientWithCookieAsync(factory, ct);
        using var ownerClient = client;
        var uploadId = Guid.NewGuid();

        // Connect SSE stream for this authenticated user & uploadId.
        using var sseCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var sseReq = new HttpRequestMessage(HttpMethod.Get, $"/events/uploads?operationId={uploadId:D}");
        using var sseRes = await ownerClient.SendAsync(sseReq, HttpCompletionOption.ResponseHeadersRead, sseCts.Token);
        sseRes.StatusCode.Should().Be(HttpStatusCode.OK);
        sseRes.Content.Headers.ContentType.Should().NotBeNull();
        sseRes.Content.Headers.ContentType.MediaType.Should().Be("text/event-stream");
        sseRes.Headers.TryGetValues("X-Accel-Buffering", out var buffering).Should().BeTrue();
        buffering.Should().Contain("no");

        await using var sseStream = await sseRes.Content.ReadAsStreamAsync(sseCts.Token);
        using var sseReader = new StreamReader(sseStream, Encoding.UTF8);

        // Wait for the initial Heartbeat frame so we know the subscription is active.
        var initialEvent = await ReadNextSseEventAsync(sseReader, sseCts.Token);
        initialEvent.EventType.Should().Be(UploadNotificationEventNames.Heartbeat);

        // Connect SignalR hub using the same authenticated session cookie.
        var signalREvents = new System.Collections.Concurrent.ConcurrentQueue<UploadProgressEvent>();
        await using var hubConnection = new Microsoft.AspNetCore.SignalR.Client.HubConnectionBuilder()
            .WithUrl(
                new Uri("http://localhost/hubs/uploads"),
                options =>
                {
                    options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                    options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
                    options.Headers.Add("Cookie", cookieHeader);
                })
            .Build();
        hubConnection.On<UploadProgressEvent>(
            UploadNotificationEventNames.UploadProgress,
            evt => signalREvents.Enqueue(evt));
        await hubConnection.StartAsync(ct);

        var sseEvents = new System.Collections.Concurrent.ConcurrentQueue<(string EventType, string Data)>();
        var sseReadTask = Task.Run(
            async () =>
            {
                try
                {
                    while (!sseCts.IsCancellationRequested)
                    {
                        var frame = await ReadNextSseEventAsync(sseReader, sseCts.Token);
                        if (frame.EventType is null)
                        {
                            break;
                        }

                        sseEvents.Enqueue((frame.EventType, frame.Data));
                    }
                }
                catch (OperationCanceledException)
                {
                    // Expected when cancelling stream at end of test.
                }
            },
            CancellationToken.None);

        // Perform a synchronous streaming upload and confirm both transports observe progress events.
        using var form = CreateTextMultipart("dual-notify.txt", "Dual transport notification payload");
        using var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/uploads/stream") { Content = form };
        uploadReq.Headers.Add("X-Upload-Id", uploadId.ToString("D"));
        using var uploadRes = await ownerClient.SendAsync(uploadReq, ct);
        uploadRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline
               && (!sseEvents.Any(e => e.EventType == UploadNotificationEventNames.UploadProgress)
                   || !signalREvents.Any(e => e.OperationId == uploadId)))
        {
            await Task.Delay(50, ct);
        }

        await sseCts.CancelAsync();
        await sseReadTask;

        var sseProgressPayloads = sseEvents
            .Where(e => e.EventType == UploadNotificationEventNames.UploadProgress)
            .Select(e => JsonSerializer.Deserialize<UploadProgressEvent>(e.Data)!)
            .ToArray();
        sseProgressPayloads.Should().NotBeEmpty();
        sseProgressPayloads.Should().OnlyContain(e => e.OperationId == uploadId);

        signalREvents.Should().Contain(e => e.OperationId == uploadId);
        signalREvents.Where(e => e.OperationId == uploadId).Select(e => e.Stage)
            .Should().Contain("Completed");
        sseProgressPayloads.Select(e => e.Stage)
            .Should().Contain("Completed");
    }

    private WebApplicationFactory<Program> CreateFactory(
        IUploadScanner scanner,
        IDictionary<string, string?>? extraConfig = null)
    {
        Directory.CreateDirectory(_tempRoot);
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((
                _,
                config) =>
            {
                var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Uploads:DataRoot"] = _tempRoot,
                };
                if (extraConfig is not null)
                {
                    foreach (var kv in extraConfig)
                    {
                        values[kv.Key] = kv.Value;
                    }
                }

                config.AddInMemoryCollection(values);
            });

            builder.ConfigureServices(services =>
            {
                services.AddFileTransfer(ft => ft
                    .ReplacePipeline(
                        "demo",
                        p => p
                            .UseStaging("shared")
                            .AllowMimeTypes("text/plain", "image/png", "application/pdf")
                            .RequireMimeExtensionMatch()
                            .UseLibmagicMimeDetector()
                            .UseScanner(_ => scanner)));
            });
        });
    }

    private static async Task<HttpClient> CreateAuthenticatedClientAsync(
        WebApplicationFactory<Program> factory,
        CancellationToken cancellationToken)
    {
        var (client, _) = await CreateAuthenticatedClientWithCookieAsync(factory, cancellationToken);
        return client;
    }

    private static async Task<(HttpClient Client, string CookieHeader)> CreateAuthenticatedClientWithCookieAsync(
        WebApplicationFactory<Program> factory,
        CancellationToken cancellationToken)
    {
        var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("http://localhost"),
                HandleCookies = true,
            });
        using var sessionReq = new HttpRequestMessage(HttpMethod.Post, "/demo/session");
        sessionReq.Headers.Add("X-Upload-Demo", "1");
        using var sessionRes = await client.SendAsync(sessionReq, cancellationToken);
        sessionRes.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var cookies = sessionRes.Headers.TryGetValues("Set-Cookie", out var setCookies)
            ? string.Join("; ", setCookies.Select(c => c.Split(';', 2)[0]))
            : string.Empty;
        return (client, cookies);
    }

    private static async Task<(string? EventType, string Data)> ReadNextSseEventAsync(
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
                return (eventType, string.Join("\n", dataLines));
            }

            if (line.Length == 0)
            {
                if (eventType is not null || dataLines.Count > 0)
                {
                    return (eventType ?? "message", string.Join("\n", dataLines));
                }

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

    private static MultipartFormDataContent CreateTextMultipart(
        string fileName,
        string content)
    {
        var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(Encoding.UTF8.GetBytes(content));
        fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse("text/plain");
        form.Add(fileContent, "files", fileName);
        return form;
    }

    private static async Task<JsonDocument> PollUntilTerminalAsync(
        HttpClient client,
        string statusUrl,
        CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var res = await client.GetAsync(statusUrl, cancellationToken);
            res.StatusCode.Should().Be(HttpStatusCode.OK);
            var json = await res.Content.ReadAsStringAsync(cancellationToken);
            var doc = JsonDocument.Parse(json);
            var status = doc.RootElement.GetProperty("status").GetString();
            if (status is "Completed" or "Rejected" or "Failed" or "Canceled" or "Expired")
            {
                return doc;
            }

            doc.Dispose();
            await Task.Delay(50, cancellationToken);
        }

        throw new TimeoutException($"Upload job at '{statusUrl}' did not reach a terminal status within 15 seconds.");
    }

    private sealed class FakeDetailedCleanScanner : IDetailedUploadScanner
    {
        public long MaximumFileBytes => 25L * 1024 * 1024;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(ScanVerdict.Clean);

        public Task<UploadScanResult> ScanDetailedAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(
                new UploadScanResult(
                    ScanVerdict.Clean,
                    "stub-engine",
                    length,
                    Engines: [new UploadScanEngineOutcome("stub-engine", ScanVerdict.Clean, length, "1.0", "db-1")]));
    }

    private sealed class FakeDetailedInfectedScanner : IDetailedUploadScanner
    {
        public long MaximumFileBytes => 25L * 1024 * 1024;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(ScanVerdict.Infected);

        public Task<UploadScanResult> ScanDetailedAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken)
        {
            var finding = new UploadScanFinding("yarax", "Rule_TestInfected");
            return Task.FromResult(
                new UploadScanResult(
                    ScanVerdict.Infected,
                    "yarax",
                    length,
                    Findings: [finding],
                    Engines:
                    [
                        new UploadScanEngineOutcome("yarax", ScanVerdict.Infected, length, Findings: [finding])
                    ]));
        }
    }

    private sealed class BlockingScanner(ManualResetEventSlim started) : IUploadScanner
    {
        public long MaximumFileBytes => 25L * 1024 * 1024;

        public async Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken)
        {
            started.Set();
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return ScanVerdict.Clean;
        }
    }
}
