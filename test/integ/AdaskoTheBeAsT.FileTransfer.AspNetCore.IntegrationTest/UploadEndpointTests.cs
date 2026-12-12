using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading.Channels;
using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using AdaskoTheBeAsT.FileTransfer.Source.Multipart;
using AdaskoTheBeAsT.Storage.Abstractions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using static AdaskoTheBeAsT.FileTransfer.AspNetCore.IntegrationTest.UploadTestAuthentication;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore.IntegrationTest;

public sealed class UploadEndpointTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "uploads-http-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task NamedRoutesUseTheirOwnSourcePipelineAndTarget()
    {
        const string pdf = "%PDF-1.7\n";
        var token = TestContext.Current.CancellationToken;
        var archiveStorage = new Mock<IWriteStorage>(MockBehavior.Strict);
        archiveStorage.SetupGet(s => s.StoreName).Returns("archive");
        archiveStorage.Setup(s => s.WriteAsync(
                It.Is<StorageWriteRequest>(r => r.Length == pdf.Length && r.ContentType == "application/pdf"),
                It.IsAny<Stream>(),
                It.IsAny<IProgress<long>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorageWriteReceipt("archive-item"));
        var builder = CreateTestBuilder();
        builder.Services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddStaging("shared", new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
            .AddBufferedFormSource("buffered")
            .AddStreamingMultipartSource("streaming")
            .AddPipeline(
                "text",
                p => p
                    .UseStaging("shared")
                    .AllowMimeTypes("text/plain")
                    .UseLibmagicMimeDetector()
                    .UseScanner(_ => new TestScanner(ScanVerdict.Clean)))
            .AddPipeline(
                "pdf",
                p => p
                    .UseStaging("shared")
                    .AllowMimeTypes("application/pdf")
                    .UseLibmagicMimeDetector()
                    .UseScanner(_ => new TestScanner(ScanVerdict.Clean)))
            .AddDirectoryTarget("disk", Path.Combine(_root, "final"))
            .AddStorageWriteTarget("archive", _ => archiveStorage.Object));
        await using var app = builder.Build();
        app.MapValidatedUpload(
            "/disk",
            new UploadEndpointOptions
            {
                SourceName = "buffered",
                PipelineName = "text",
                TargetName = "disk",
                AuthorizationPolicy = "upload",
            });
        app.MapValidatedUpload(
            "/archive",
            new UploadEndpointOptions
            {
                SourceName = "streaming",
                PipelineName = "pdf",
                TargetName = "archive",
                AuthorizationPolicy = "upload",
            });
        await app.StartAsync(token);
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Should().ContainSingle().Which) };

        using var diskRequest = Post("disk", Guid.NewGuid(), "alice", "plain text\n");
        using var stored = await http.SendAsync(diskRequest, token);
        stored.StatusCode.Should().Be(HttpStatusCode.OK);
        var final = Directory.EnumerateFiles(Path.Combine(_root, "final")).Should().ContainSingle().Which;
        (await File.ReadAllTextAsync(final, token)).Should().Be("plain text\n");
        archiveStorage.VerifyNoOtherCalls();

        using var wrongRequest = Post("archive", Guid.NewGuid(), "alice", "plain text\n");
        using var rejected = await http.SendAsync(wrongRequest, token);
        rejected.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
        archiveStorage.VerifyNoOtherCalls();

        using var archiveRequest = Post("archive", Guid.NewGuid(), "alice", pdf);
        using var archived = await http.SendAsync(archiveRequest, token);
        archived.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = (await archived.Content.ReadFromJsonAsync<UploadBatchResult>(cancellationToken: token))!;
        result.Files.Should().ContainSingle().Which.Storage.Id.Should().Be("archive-item");
        archiveStorage.VerifyAll();
        Directory.EnumerateFiles(Path.Combine(_root, "final")).Should().ContainSingle();
        Directory.EnumerateFileSystemEntries(Path.Combine(_root, "staging")).Should().BeEmpty();
    }

    [Theory]
    [InlineData("missing-source", "pdf", "archive", "*upload source*'missing-source'*")]
    [InlineData("streaming", "missing-pipeline", "archive", "*upload pipeline*'missing-pipeline'*")]
    [InlineData("streaming", "pdf", "missing-target", "*upload target*'missing-target'*")]
    public async Task MappingEndpointValidatesRegisteredSourcePipelineAndTargetAtStartup(
        string sourceName,
        string pipelineName,
        string targetName,
        string expectedMessage)
    {
        var builder = CreateTestBuilder();
        builder.Services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddStreamingMultipartSource("streaming")
            .AddPipeline(
                "pdf",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
                    .AllowMimeTypes("application/pdf")
                    .UseLibmagicMimeDetector()
                    .UseScanner(_ => new TestScanner(ScanVerdict.Clean)))
            .AddDirectoryTarget("archive", Path.Combine(_root, "final")));
        await using var app = builder.Build();

        Action map = () => app.MapValidatedUpload(
            "/archive",
            new UploadEndpointOptions
            {
                SourceName = sourceName,
                PipelineName = pipelineName,
                TargetName = targetName,
                AuthorizationPolicy = "upload",
            });

        map.Should().ThrowExactly<InvalidOperationException>().WithMessage(expectedMessage);
    }

    [Fact]
    public async Task MappingEndpointRejectsPipelineReferencingMissingSharedStaging()
    {
        var builder = CreateTestBuilder();
        builder.Services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddBufferedFormSource("buffered")
            .AddPipeline(
                "docs",
                p => p
                    .UseStaging("unknown-staging")
                    .AllowMimeTypes("text/plain")
                    .UseLibmagicMimeDetector()
                    .UseScanner(_ => new TestScanner(ScanVerdict.Clean)))
            .AddDirectoryTarget("disk", Path.Combine(_root, "final")));
        await using var app = builder.Build();

        Action map = () => app.MapValidatedUpload(
            "/docs",
            new UploadEndpointOptions
            {
                SourceName = "buffered",
                PipelineName = "docs",
                TargetName = "disk",
                AuthorizationPolicy = "upload",
            });

        map.Should().ThrowExactly<InvalidOperationException>().WithMessage("*unknown-staging*");
    }

    [Fact]
    public async Task HttpUploadExecutorCanBeInvokedDirectlyFromCustomEndpoints()
    {
        var token = TestContext.Current.CancellationToken;
        var builder = CreateTestBuilder();
        builder.Services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddStreamingMultipartSource("streaming")
            .AddDefaultPipeline(p => p
                .UseStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
                .AllowMimeTypes("text/plain")
                .UseLibmagicMimeDetector()
                .UseScanner(_ => new TestScanner(ScanVerdict.Clean)))
            .AddDirectoryTarget("disk", Path.Combine(_root, "final")));
        await using var app = builder.Build();
        app.MapPost(
            "/custom",
            async (
                HttpContext context,
                IHttpUploadExecutor executor) =>
            {
                var result = await executor.ExecuteAsync(
                    context,
                    new UploadExecutionOptions
                    {
                        SourceName = "streaming",
                        TargetName = "disk"
                    },
                    cancellationToken: context.RequestAborted);
                return Results.Ok(result);
            }).RequireAuthorization("upload");
        await app.StartAsync(token);
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Should().ContainSingle().Which) };

        using var request = Post("custom", Guid.NewGuid(), "alice", "via executor\n");
        using var response = await http.SendAsync(request, token);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = (await response.Content.ReadFromJsonAsync<UploadBatchResult>(cancellationToken: token))!;
        var file = result.Files.Should().ContainSingle().Which;
        (await File.ReadAllTextAsync(Path.Combine(_root, "final", file.Storage.Id), token)).Should()
            .Be("via executor\n");
    }

    [Theory]
    [InlineData("buffered")]
    [InlineData("streaming")]
    public async Task BothModesReachTheSameMimeScannerAndStorageStages(string endpoint)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        await using var app = await StartAppAsync(token);
        var origin = new Uri(app.Urls.Should().ContainSingle().Which);
        using var http = new HttpClient { BaseAddress = origin };
        var aliceEvents = Channel.CreateUnbounded<(Guid Id, string Stage)>();
        var bobEvents = Channel.CreateUnbounded<(Guid Id, string Stage)>();
        await using var alice = Connect(origin, "alice", aliceEvents.Writer);
        await using var bob = Connect(origin, "bob", bobEvents.Writer);
        using var anonymous = await http.PostAsync("progress/negotiate?negotiateVersion=1", null, token);
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await alice.StartAsync(token);
        await bob.StartAsync(token);

        var id = Guid.NewGuid();
        using var request = Post(endpoint, id, "alice", "clean text document\n");
        using var response = await http.SendAsync(request, token);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = (await response.Content.ReadFromJsonAsync<UploadBatchResult>(cancellationToken: token))!;
        var file = result.Files.Should().ContainSingle().Which;
        file.File.MimeType.Should().Be("text/plain");
        (await File.ReadAllTextAsync(Path.Combine(_root, "final", file.Storage.Id), token)).Should()
            .Be("clean text document\n");
        result.Fields.Should().ContainSingle().Which.Should().Be(new UploadField("tag", "sample"));
        var aliceStages = new List<string>();
        while (aliceStages.LastOrDefault() != "Completed")
        {
            var (operationId, stage) = await aliceEvents.Reader.ReadAsync(token);
            operationId.Should().Be(id);
            aliceStages.Add(stage);
        }

        aliceStages.Distinct().Should().Equal("Receiving", "CheckingMime", "Scanning", "Storing", "Completed");
        bobEvents.Reader.TryRead(out _).Should().BeFalse();
        Directory.GetDirectories(Path.Combine(_root, "staging")).Should().BeEmpty();
    }

    [Theory]
    [InlineData("buffered", true, false)]
    [InlineData("buffered", false, false)]
    [InlineData("streaming", true, false)]
    [InlineData("streaming", false, false)]
    [InlineData("streaming", true, true)]
    [InlineData("streaming", false, true)]
    public async Task ReportsLiveRequestAndDestinationProgressInOrder(
        string endpoint,
        bool knownLength,
        bool manifest)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        var finishSending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishStoring = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = await StartAppAsync(token, storage: new PausedStorage(finishStoring.Task));
        var origin = new Uri(app.Urls.Should().ContainSingle().Which);
        using var http = new HttpClient { BaseAddress = origin };
        var events = Channel.CreateUnbounded<ProgressEvent>();
        var otherUser = Channel.CreateUnbounded<ProgressEvent>();
        await using var alice = ConnectDetailed(origin, "alice", events.Writer);
        await using var bob = ConnectDetailed(origin, "bob", otherUser.Writer);
        await alice.StartAsync(token);
        await bob.StartAsync(token);

        const int fileLength = 128 * 1024;
        var id = Guid.NewGuid();
        using var request = Post(
            endpoint,
            id,
            "alice",
            new string('a', fileLength - 1) + "\n",
            manifest ? $"[{fileLength}]" : null);
        using var original = request.Content!;
        var bytes = await original.ReadAsByteArrayAsync(token);
        request.Content = new PausedContent(bytes, original.Headers.ContentType!, knownLength, finishSending.Task);
        request.Headers.TransferEncodingChunked = !knownLength;

        var send = http.SendAsync(request, token);
        try
        {
            var start = await NextAsync();
            var length = knownLength && !manifest ? bytes.Length : (long?)null;
            start.Should().Be(new ProgressEvent(id, "Receiving", null, 0, length, length.HasValue ? 0 : null));
            if (manifest)
            {
                length = fileLength;
                (await NextAsync()).Should().Be(new ProgressEvent(id, "Receiving", null, 0, length, 0));
            }

            var transferring = await NextAsync();
            transferring.Stage.Should().Be("Receiving");
            transferring.FileNumber.Should().Be(manifest ? 1 : null);
            transferring.Bytes.Should().BeInRange(1, bytes.Length / 2);
            transferring.Total.Should().Be(length);
            transferring.Percentage.Should().Be((int?)(transferring.Bytes * 100 / length));
            send.IsCompleted.Should().BeFalse();
            finishSending.SetResult();

            var receiving = new List<ProgressEvent>
            {
                start,
                transferring
            };
            var step = await NextAsync();
            while (step.Stage == "Receiving")
            {
                receiving.Add(step);
                step = await NextAsync();
            }

            receiving.Should().BeInAscendingOrder(update => update.Bytes);
            var received = manifest ? fileLength : bytes.Length;
            receiving[^1].Should().Be(new ProgressEvent(id, "Receiving", null, received, received, 100));
            receiving.SkipLast(1).Should().NotContain(e => e.Percentage == 100);
            step.Should().Be(new ProgressEvent(id, "CheckingMime", 1, null, fileLength, null));
            (await NextAsync()).Should().Be(new ProgressEvent(id, "Scanning", 1, null, fileLength, null));
            (await NextAsync()).Should().Be(new ProgressEvent(id, "Storing", 1, 0, fileLength, 0));
            (await NextAsync()).Should().Be(new ProgressEvent(id, "Storing", 1, fileLength / 2, fileLength, 50));
            send.IsCompleted.Should().BeFalse();
            finishStoring.SetResult();

            (await NextAsync()).Should().Be(new ProgressEvent(id, "Storing", 1, fileLength, fileLength, 100));
            (await NextAsync()).Should().Be(new ProgressEvent(id, "Completed", null, null, null, null));
            using var response = await send;
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            otherUser.Reader.TryRead(out _).Should().BeFalse();
        }
        finally
        {
            finishSending.TrySetResult();
            finishStoring.TrySetResult();
        }

        async ValueTask<ProgressEvent> NextAsync()
        {
            var update = await events.Reader.ReadAsync(token);
            update.Id.Should().Be(id);
            return update;
        }
    }

    [Theory]
    [InlineData("buffered")]
    [InlineData("streaming")]
    public async Task NeitherModePublishesOnScannerRejection(string endpoint)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        await using var app = await StartAppAsync(deadline.Token, ScanVerdict.Infected);
        var origin = new Uri(app.Urls.Should().ContainSingle().Which);
        using var http = new HttpClient { BaseAddress = origin };
        var events = Channel.CreateUnbounded<ProgressEvent>();
        await using var hub = ConnectDetailed(origin, "alice", events.Writer);
        await hub.StartAsync(deadline.Token);
        var id = Guid.NewGuid();
        using var request = Post(endpoint, id, "alice", "content flagged by the test scanner\n");
        using var response = await http.SendAsync(request, deadline.Token);
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadAsStringAsync(deadline.Token)).Should().Contain("Malware");
        Directory.Exists(Path.Combine(_root, "final")).Should().BeFalse();
        Directory.GetDirectories(Path.Combine(_root, "staging")).Should().BeEmpty();
        var stages = new List<string>();
        while (stages.LastOrDefault() != "Rejected")
        {
            var update = await events.Reader.ReadAsync(deadline.Token);
            update.Id.Should().Be(id);
            stages.Add(update.Stage);
        }

        stages.Distinct().Should().Equal("Receiving", "CheckingMime", "Scanning", "Rejected");
    }

    public static bool LargeUploadsEnabled => Environment.GetEnvironmentVariable("UPLOADS_LARGE_TESTS") == "1";

    [Theory]
    [InlineData("[2]")]
    [InlineData("[13,1]")]
    [InlineData("[-1]")]
    [InlineData("not json")]
    [InlineData("")]
    public async Task RefusesMissingInvalidOrFalseManifestBeforeScanningOrStoring(string manifest)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await StartAppAsync(token);
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Should().ContainSingle().Which) };
        using var request = Post(
            "streaming",
            Guid.NewGuid(),
            "alice",
            "upload bytes\n",
            manifest.Length > 0 ? manifest : null);
        if (manifest.Length == 0)
        {
            request.Headers.Add("X-Upload-Manifest", "1");
        }

        using var response = await http.SendAsync(request, token);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        Directory.Exists(Path.Combine(_root, "final")).Should().BeFalse();
        Directory.GetDirectories(Path.Combine(_root, "staging")).Should().BeEmpty();
    }

    [Fact(
        Skip = "Set UPLOADS_LARGE_TESTS=1 to test the 2 GiB streaming endpoint boundary.",
        SkipUnless = nameof(LargeUploadsEnabled))]
    [Trait("Category", "LargeUpload")]
    public async Task StreamingEndpointAcceptsExactlyTwoGiBAndRejectsOneByteOver()
    {
        const long expected = 2_147_483_648L;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        var storage = new BoundaryStorage();
        await using var app = await StartAppAsync(token, scanner: new BoundaryScanner(), storage: storage);
        using var http = new HttpClient
        {
            BaseAddress = new Uri(app.Urls.Should().ContainSingle().Which),
            Timeout = Timeout.InfiniteTimeSpan
        };
        foreach (var size in new[] { expected, expected + 1 })
        {
            using var request =
                new HttpRequestMessage(HttpMethod.Post, "streaming") { Content = new GeneratedFile(size) };
            request.Headers.Add(UserHeader, "alice");
            request.Headers.Add("X-Upload-Id", Guid.NewGuid().ToString("D"));
            request.Content.Headers.ContentLength.Should().BeNull();
            using var response = await http.SendAsync(request, token);
            response.StatusCode.Should()
                .Be(size == expected ? HttpStatusCode.OK : HttpStatusCode.RequestEntityTooLarge);
            Directory.GetDirectories(Path.Combine(_root, "staging")).Should().BeEmpty();
        }

        storage.Lengths.Should().ContainSingle().Which.Should().Be(expected);
    }

    private async Task<WebApplication> StartAppAsync(
        CancellationToken token,
        ScanVerdict verdict = ScanVerdict.Clean,
        IUploadScanner? scanner = null,
        IUploadStorage? storage = null)
    {
        var builder = CreateTestBuilder();
        builder.Services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddBufferedFormSource("buffered")
            .AddStreamingMultipartSource("streaming")
            .AddDefaultPipeline(p => p
                .UseStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
                .AllowMimeTypes("text/plain")
                .UseLibmagicMimeDetector()
                .UseScanner(_ => scanner ?? new TestScanner(verdict)))
            .AddTarget("disk", _ => storage ?? new DirectoryUploadStorage(Path.Combine(_root, "final"))));
        var app = builder.Build();
        app.MapValidatedUpload(
            "/buffered",
            new UploadEndpointOptions
            {
                SourceName = "buffered",
                TargetName = "disk",
                AuthorizationPolicy = "upload",
            });
        app.MapValidatedUpload(
            "/streaming",
            new UploadEndpointOptions
            {
                SourceName = "streaming",
                TargetName = "disk",
                AuthorizationPolicy = "upload",
            });
        app.MapUploadProgress("/progress");
        await app.StartAsync(token);
        return app;
    }

    private static WebApplicationBuilder CreateTestBuilder()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Services.AddAuthentication(SchemeName)
            .AddScheme<AuthenticationSchemeOptions, UploadTestAuthentication>(SchemeName, null);
        builder.Services.AddAuthorizationBuilder().AddPolicy("upload", policy => policy.RequireAuthenticatedUser());
        return builder;
    }

    private static HubConnection Connect(
        Uri origin,
        string user,
        ChannelWriter<(Guid, string)> events)
    {
        var hub = new HubConnectionBuilder().WithUrl(
            new Uri(origin, "progress"),
            options => options.Headers.Add(UserHeader, user)).Build();
        hub.On<Guid, string, int?, long?, long?>(
            "UploadProgress",
            (
                id,
                stage,
                _,
                _,
                _) => events.TryWrite((id, stage)));
        return hub;
    }

    private static HubConnection ConnectDetailed(
        Uri origin,
        string user,
        ChannelWriter<ProgressEvent> events)
    {
        var hub = new HubConnectionBuilder().WithUrl(
            new Uri(origin, "progress"),
            options => options.Headers.Add(UserHeader, user)).Build();
        hub.On<Guid, string, int?, long?, long?, int?>(
            "UploadProgressDetailed",
            (
                    id,
                    stage,
                    fileNumber,
                    bytes,
                    total,
                    percentage) =>
                events.TryWrite(new ProgressEvent(id, stage, fileNumber, bytes, total, percentage)));
        return hub;
    }

    private sealed record ProgressEvent(
        Guid Id,
        string Stage,
        int? FileNumber,
        long? Bytes,
        long? Total,
        int? Percentage);

    private static HttpRequestMessage Post(
        string path,
        Guid id,
        string user,
        string file,
        string? manifest = null)
    {
        var form = new MultipartFormDataContent();
        if (manifest is not null)
        {
            form.Add(new StringContent(manifest), "__uploadFileSizes");
        }

        form.Add(new StringContent("sample"), "tag");
        var part = new StringContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/pdf"); // Deliberately not trusted.
        form.Add(part, "files", "fake.pdf");
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = form };
        request.Headers.Add(UserHeader, user);
        request.Headers.Add("X-Upload-Id", id.ToString("D"));
        if (manifest is not null)
        {
            request.Headers.Add("X-Upload-Manifest", "1");
        }

        if (path == "streaming")
        {
            request.Headers.TransferEncodingChunked = true;
        }

        return request;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class TestScanner(ScanVerdict verdict) : IUploadScanner
    {
        public long MaximumFileBytes => 64 * 1024 * 1024;

        public async Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken)
        {
            using var reader = new StreamReader(source, leaveOpen: true);
            (await reader.ReadToEndAsync(cancellationToken)).Should().Contain("\n");
            source.Position.Should().Be(length);
            return verdict;
        }
    }

    private sealed class BoundaryScanner : IUploadScanner
    {
        public long MaximumFileBytes => 2_147_483_648L;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken)
        {
            length.Should().Be(2_147_483_648L);
            source.Length.Should().Be(length);
            source.Position.Should().Be(0);
            return Task.FromResult(ScanVerdict.Clean);
        }
    }

    private sealed class BoundaryStorage : IUploadStorage
    {
        public List<long> Lengths { get; } = [];

        public async Task<StorageReceipt> StoreAsync(
            ValidatedUpload file,
            Stream source,
            CancellationToken cancellationToken)
        {
            source.Length.Should().Be(file.Length);
            source.Position.Should().Be(0);
            var last = new byte[1];
            source.Seek(-1, SeekOrigin.End);
            await source.ReadExactlyAsync(last, cancellationToken);
            last[0].Should().Be((byte)'a');
            Lengths.Add(file.Length);
            return new StorageReceipt(file.Key);
        }

        public Task DeleteAsync(
            StorageReceipt receipt,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No confirmed write should need rollback in this test.");
    }

    private sealed class PausedStorage(Task finish) : IUploadStorage
    {
        public Task<StorageReceipt> StoreAsync(
            ValidatedUpload file,
            Stream source,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Expected the progress overload.");

        public async Task<StorageReceipt> StoreAsync(
            ValidatedUpload file,
            Stream source,
            IProgress<long> progress,
            CancellationToken cancellationToken)
        {
            var firstHalf = new byte[file.Length / 2];
            await source.ReadExactlyAsync(firstHalf, cancellationToken);
            progress.Report(firstHalf.Length);
            await source.CopyToAsync(Stream.Null, cancellationToken);
            progress.Report(file.Length);
            await finish.WaitAsync(cancellationToken);
            return new StorageReceipt(file.Key);
        }

        public Task DeleteAsync(
            StorageReceipt receipt,
            CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class PausedContent : HttpContent
    {
        private readonly byte[] _bytes;
        private readonly bool _knownLength;
        private readonly Task _finish;

        public PausedContent(
            byte[] bytes,
            MediaTypeHeaderValue type,
            bool knownLength,
            Task finish)
        {
            _bytes = bytes;
            _knownLength = knownLength;
            _finish = finish;
            Headers.ContentType = type;
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _bytes.Length;
            return _knownLength;
        }

        protected override Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context,
            CancellationToken token)
        {
            await stream.WriteAsync(_bytes.AsMemory(0, _bytes.Length / 2), token);
            await stream.FlushAsync(token);
            await _finish.WaitAsync(token);
            await stream.WriteAsync(_bytes.AsMemory(_bytes.Length / 2), token);
        }
    }

    private sealed class GeneratedFile : HttpContent
    {
        private readonly long _length;

        public GeneratedFile(long length)
        {
            _length = length;
            Headers.ContentType = new("multipart/form-data") { Parameters = { new("boundary", "boundary-test") } };
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context,
            CancellationToken token)
        {
            await stream.WriteAsync(
                "--boundary-test\r\nContent-Disposition: form-data; name=\"file\"; filename=\"upload.txt\"\r\n\r\n"u8
                    .ToArray(),
                token);
            var buffer = new byte[128 * 1024];
            buffer.AsSpan().Fill((byte)'a');
            for (var remaining = _length; remaining > 0;)
            {
                var size = (int)Math.Min(remaining, buffer.Length);
                await stream.WriteAsync(buffer.AsMemory(0, size), token);
                remaining -= size;
            }

            await stream.WriteAsync("\r\n--boundary-test--\r\n"u8.ToArray(), token);
        }
    }
}
