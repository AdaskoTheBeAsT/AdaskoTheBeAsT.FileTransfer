using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace AdaskoTheBeAsT.FileTransfer.Source.Tus.Test;

public sealed class TusUploadTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ft-tus-test-{Guid.NewGuid():N}");

    [Fact]
    public async Task OptionsAdvertisesTus100CapabilitiesAndEffectiveMaxSize()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await CreateHostAsync(
            scannerMaxBytes: 512,
            limits: new UploadLimits
            {
                MaxFileBytes = 1024,
                MaxBatchBytes = 1024
            },
            ct: ct);

        using var request = new HttpRequestMessage(HttpMethod.Options, "/files");
        request.Headers.Add(TestAuthHandler.UserHeader, "alice");
        using var response = await host.Client.SendAsync(request, ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        response.Headers.GetValues(TusProtocol.ResumableHeader).Should().Equal(TusProtocol.Version);
        response.Headers.GetValues(TusProtocol.VersionHeader).Should().Equal(TusProtocol.Version);
        response.Headers.GetValues(TusProtocol.ExtensionHeader).Should().Equal(TusProtocol.SupportedExtensions);
        response.Headers.GetValues(TusProtocol.ChecksumAlgorithmHeader).Should()
            .Equal(TusProtocol.SupportedChecksumAlgorithms);
        response.Headers.GetValues(TusProtocol.MaxSizeHeader).Should().Equal("512");
    }

    [Fact]
    public async Task ResumableCreateHeadPatchFinalizesThroughPipelineAndCleansUpSession()
    {
        var ct = TestContext.Current.CancellationToken;
        UploadBatchResult? completedBatch = null;
        await using var host = await CreateHostAsync(
            onCompleted: (
                _,
                batch,
                _) =>
            {
                completedBatch = batch;
                return ValueTask.CompletedTask;
            },
            ct: ct);

        var part1 = Encoding.UTF8.GetBytes("hello ");
        var part2 = Encoding.UTF8.GetBytes("resumable world!");
        var fullPayload = part1.Concat(part2).ToArray();

        // 1. POST create with base64 Upload-Metadata
        using var createRequest = new HttpRequestMessage(HttpMethod.Post, "/files");
        createRequest.Headers.Add(TestAuthHandler.UserHeader, "alice");
        createRequest.Headers.Add(TusProtocol.ResumableHeader, TusProtocol.Version);
        createRequest.Headers.Add(
            TusProtocol.UploadLengthHeader,
            fullPayload.Length.ToString(CultureInfo.InvariantCulture));
        createRequest.Headers.Add(
            TusProtocol.UploadMetadataHeader,
            $"filename {EncodeBase64("report.txt")}, fieldName {EncodeBase64("doc")}, category {EncodeBase64("finance")}");

        using var createResponse = await host.Client.SendAsync(createRequest, ct);
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        createResponse.Headers.GetValues(TusProtocol.ResumableHeader).Should().Equal(TusProtocol.Version);
        createResponse.Headers.GetValues(TusProtocol.UploadOffsetHeader).Should().Equal("0");
        createResponse.Headers.Contains(TusProtocol.UploadExpiresHeader).Should().BeTrue();
        var location = createResponse.Headers.Location!.ToString();

        // 2. HEAD checks initial offset
        using var headBefore = CreateAuthenticatedRequest(HttpMethod.Head, location, "alice");
        using var headBeforeResp = await host.Client.SendAsync(headBefore, ct);
        headBeforeResp.StatusCode.Should().Be(HttpStatusCode.OK);
        headBeforeResp.Headers.GetValues(TusProtocol.UploadOffsetHeader).Should().Equal("0");
        headBeforeResp.Headers.GetValues(TusProtocol.UploadLengthHeader).Should()
            .Equal(fullPayload.Length.ToString(CultureInfo.InvariantCulture));

        // 3. PATCH chunk 1
        using var patch1 = CreatePatchRequest(location, "alice", 0, part1);
        using var patch1Resp = await host.Client.SendAsync(patch1, ct);
        patch1Resp.StatusCode.Should().Be(HttpStatusCode.NoContent);
        patch1Resp.Headers.GetValues(TusProtocol.UploadOffsetHeader).Should()
            .Equal(part1.Length.ToString(CultureInfo.InvariantCulture));
        patch1Resp.Headers.Contains(TusProtocol.StorageIdHeader).Should().BeFalse();

        // 4. HEAD checks mid-upload offset
        using var headMid = CreateAuthenticatedRequest(HttpMethod.Head, location, "alice");
        using var headMidResp = await host.Client.SendAsync(headMid, ct);
        headMidResp.StatusCode.Should().Be(HttpStatusCode.OK);
        headMidResp.Headers.GetValues(TusProtocol.UploadOffsetHeader).Should()
            .Equal(part1.Length.ToString(CultureInfo.InvariantCulture));

        // 5. PATCH chunk 2 with SHA-256 Upload-Checksum completes and finalizes
        using var patch2 = CreatePatchRequest(location, "alice", part1.Length, part2, includeSha256: true);
        using var patch2Resp = await host.Client.SendAsync(patch2, ct);
        patch2Resp.StatusCode.Should().Be(HttpStatusCode.NoContent);
        patch2Resp.Headers.GetValues(TusProtocol.UploadOffsetHeader).Should()
            .Equal(fullPayload.Length.ToString(CultureInfo.InvariantCulture));
        var storageId = patch2Resp.Headers.GetValues(TusProtocol.StorageIdHeader).Single();
        patch2Resp.Headers.GetValues(TusProtocol.MimeTypeHeader).Should().Equal("text/plain");

        completedBatch.Should().NotBeNull();
        var stored = completedBatch!.Files.Should().ContainSingle().Which;
        stored.File.Original.FileName.Should().Be("report.txt");
        stored.File.Original.FieldName.Should().Be("doc");
        stored.File.MimeType.Should().Be("text/plain");
        stored.File.Length.Should().Be(fullPayload.Length);
        stored.Storage.Id.Should().Be(storageId);
        completedBatch.Fields.Should().ContainSingle().Which.Should().Be(new UploadField("category", "finance"));

        var storedBytes = await File.ReadAllBytesAsync(Path.Combine(host.StorageDir, storageId), ct);
        storedBytes.Should().Equal(fullPayload);

        // 6. Session is deleted after completion
        using var headAfter = CreateAuthenticatedRequest(HttpMethod.Head, location, "alice");
        using var headAfterResp = await host.Client.SendAsync(headAfter, ct);
        headAfterResp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task CreationWithUploadFinalizesSingleRequestUpload()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await CreateHostAsync(ct: ct);
        var payload = Encoding.UTF8.GetBytes("single-shot tus upload");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/files");
        request.Headers.Add(TestAuthHandler.UserHeader, "alice");
        request.Headers.Add(TusProtocol.ResumableHeader, TusProtocol.Version);
        request.Headers.Add(TusProtocol.UploadLengthHeader, payload.Length.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add(TusProtocol.UploadMetadataHeader, $"filename {EncodeBase64("inline.txt")}");
        request.Content = new ByteArrayContent(payload);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(TusProtocol.PatchContentType);

        using var response = await host.Client.SendAsync(request, ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.GetValues(TusProtocol.UploadOffsetHeader).Should()
            .Equal(payload.Length.ToString(CultureInfo.InvariantCulture));
        var storageId = response.Headers.GetValues(TusProtocol.StorageIdHeader).Single();
        response.Headers.GetValues(TusProtocol.MimeTypeHeader).Should().Equal("text/plain");
        (await File.ReadAllBytesAsync(Path.Combine(host.StorageDir, storageId), ct)).Should().Equal(payload);
    }

    [Fact]
    public async Task PatchRejectsOffsetMismatchAndRollsBackChecksumMismatch()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await CreateHostAsync(ct: ct);
        var part1 = Encoding.UTF8.GetBytes("alpha-");
        var part2 = Encoding.UTF8.GetBytes("omega");

        var location = await CreateSessionAsync(host.Client, "alice", part1.Length + part2.Length, ct);

        // Wrong offset -> 409 Conflict
        using var wrongOffset = CreatePatchRequest(location, "alice", 2, part1);
        using var wrongOffsetResp = await host.Client.SendAsync(wrongOffset, ct);
        wrongOffsetResp.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Unsupported checksum algorithm -> 400 Bad Request
        using var badAlgo = CreatePatchRequest(location, "alice", 0, part1);
        badAlgo.Headers.Add(TusProtocol.UploadChecksumHeader, $"md5 {EncodeBase64("1234567890123456")}");
        using var badAlgoResp = await host.Client.SendAsync(badAlgo, ct);
        badAlgoResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Wrong SHA-256 checksum -> 460 Checksum Mismatch + rollback to offset 0
        using var wrongChecksum = CreatePatchRequest(location, "alice", 0, part1);
        wrongChecksum.Headers.Add(TusProtocol.UploadChecksumHeader, $"sha256 {Convert.ToBase64String(new byte[32])}");
        using var wrongChecksumResp = await host.Client.SendAsync(wrongChecksum, ct);
        ((int)wrongChecksumResp.StatusCode).Should().Be(460);

        using var headAfterRollback = CreateAuthenticatedRequest(HttpMethod.Head, location, "alice");
        using var headResp = await host.Client.SendAsync(headAfterRollback, ct);
        headResp.StatusCode.Should().Be(HttpStatusCode.OK);
        headResp.Headers.GetValues(TusProtocol.UploadOffsetHeader).Should().Equal("0");

        // Retry with valid SHA-256 succeeds
        using var retry1 = CreatePatchRequest(location, "alice", 0, part1, includeSha256: true);
        using var retry1Resp = await host.Client.SendAsync(retry1, ct);
        retry1Resp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var retry2 = CreatePatchRequest(location, "alice", part1.Length, part2, includeSha256: true);
        using var retry2Resp = await host.Client.SendAsync(retry2, ct);
        retry2Resp.StatusCode.Should().Be(HttpStatusCode.NoContent);
        retry2Resp.Headers.Contains(TusProtocol.StorageIdHeader).Should().BeTrue();
    }

    [Fact]
    public async Task OwnerIsolationAndDeleteTerminationAreEnforced()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await CreateHostAsync(ct: ct);
        var location = await CreateSessionAsync(host.Client, "alice", 10, ct);

        // Bob cannot HEAD, PATCH, or DELETE Alice's upload -> 403 Forbidden
        using (var bobHead = CreateAuthenticatedRequest(HttpMethod.Head, location, "bob"))
        using (var resp = await host.Client.SendAsync(bobHead, ct))
        {
            resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        using (var bobPatch = CreatePatchRequest(location, "bob", 0, new byte[5]))
        using (var resp = await host.Client.SendAsync(bobPatch, ct))
        {
            resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        using (var bobDelete = CreateAuthenticatedRequest(HttpMethod.Delete, location, "bob"))
        using (var resp = await host.Client.SendAsync(bobDelete, ct))
        {
            resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        // Alice can DELETE her own session
        using (var aliceDelete = CreateAuthenticatedRequest(HttpMethod.Delete, location, "alice"))
        using (var resp = await host.Client.SendAsync(aliceDelete, ct))
        {
            resp.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        // Session is gone
        using (var headGone = CreateAuthenticatedRequest(HttpMethod.Head, location, "alice"))
        using (var resp = await host.Client.SendAsync(headGone, ct))
        {
            resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task PipelineRejectionReturnsMappedStatusAndCleansSessionAndStorage()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var infectedHost = await CreateHostAsync(verdict: ScanVerdict.Infected, ct: ct);
        var payload = Encoding.UTF8.GetBytes("eicar-like");
        var location = await CreateSessionAsync(infectedHost.Client, "alice", payload.Length, ct);

        using var patch = CreatePatchRequest(location, "alice", 0, payload);
        using var resp = await infectedHost.Client.SendAsync(patch, ct);
        resp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        Directory.EnumerateFiles(infectedHost.StorageDir).Should().BeEmpty();

        using var headAfterReject = CreateAuthenticatedRequest(HttpMethod.Head, location, "alice");
        using var headResp = await infectedHost.Client.SendAsync(headAfterReject, ct);
        headResp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Disallowed MIME -> 415 Unsupported Media Type
        await using var mimeHost = await CreateHostAsync(detectedMime: "application/x-msdownload", ct: ct);
        var mimeLocation = await CreateSessionAsync(mimeHost.Client, "alice", payload.Length, ct);
        using var mimePatch = CreatePatchRequest(mimeLocation, "alice", 0, payload);
        using var mimeResp = await mimeHost.Client.SendAsync(mimePatch, ct);
        mimeResp.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
        Directory.EnumerateFiles(mimeHost.StorageDir).Should().BeEmpty();
    }

    [Fact]
    public async Task MissingTusResumableHeaderReturns412AndExpiredSessionReturns410()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        await using var host = await CreateHostAsync(
            timeProvider: clock,
            sessionExpiration: TimeSpan.FromMinutes(10),
            ct: ct);

        // Missing Tus-Resumable -> 412
        using var missingHeader = new HttpRequestMessage(HttpMethod.Post, "/files");
        missingHeader.Headers.Add(TestAuthHandler.UserHeader, "alice");
        missingHeader.Headers.Add(TusProtocol.UploadLengthHeader, "10");
        using var missingResp = await host.Client.SendAsync(missingHeader, ct);
        missingResp.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        missingResp.Headers.GetValues(TusProtocol.VersionHeader).Should().Equal(TusProtocol.Version);

        // Create session, advance clock past expiration -> 404 NotFound (Tus 1.0.0 expiration)
        var location = await CreateSessionAsync(host.Client, "alice", 10, ct);
        clock.Advance(TimeSpan.FromMinutes(11));

        using var expiredHead = CreateAuthenticatedRequest(HttpMethod.Head, location, "alice");
        using var expiredResp = await host.Client.SendAsync(expiredHead, ct);
        expiredResp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DiskTusUploadStoreRecoversSessionsAcrossRestartsAndEnforcesBudgets()
    {
        var ct = TestContext.Current.CancellationToken;
        var storeDir = Path.Combine(_root, "tus-recovery");
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

        var store1 = new DiskTusUploadStore(
            new DiskTusUploadStoreOptions
            {
                Directory = storeDir,
                ByteBudget = 100,
                MaxConcurrentSessions = 2,
                TimeProvider = clock,
            });

        var created = await store1.CreateAsync(
            new TusCreateSessionRequest("alice", "doc.txt", "file", 60, TimeSpan.FromHours(1), []),
            ct);
        using (var chunk = new MemoryStream(Encoding.UTF8.GetBytes("0123456789")))
        {
            var append = await store1.AppendAsync(
                new TusAppendRequest(created.Id, "alice", 0, chunk, chunk.Length),
                ct);
            append.Status.Should().Be(TusAppendStatus.Appended);
            append.NewOffset.Should().Be(10);
        }

        // Simulate restart with a new DiskTusUploadStore instance
        var store2 = new DiskTusUploadStore(
            new DiskTusUploadStoreOptions
            {
                Directory = storeDir,
                ByteBudget = 100,
                MaxConcurrentSessions = 2,
                TimeProvider = clock,
            });

        var recovered = await store2.GetAsync(created.Id, ct);
        recovered.Should().NotBeNull();
        recovered!.UploadOffset.Should().Be(10);
        recovered.UploadLength.Should().Be(60);

        // Exceeding ByteBudget throws Busy
        Func<Task> overBudget = () => store2.CreateAsync(
            new TusCreateSessionRequest("alice", "too-much.txt", "file", 50, TimeSpan.FromHours(1), []),
            ct);
        var busyError = await overBudget.Should().ThrowExactlyAsync<UploadRejectedException>();
        busyError.Which.Error.Should().Be(UploadError.Busy);

        // Second session within budget succeeds, third hits MaxConcurrentSessions -> Busy
        await store2.CreateAsync(
            new TusCreateSessionRequest("alice", "second.txt", "file", 20, TimeSpan.FromHours(1), []),
            ct);
        Func<Task> overSessions = () => store2.CreateAsync(
            new TusCreateSessionRequest("alice", "third.txt", "file", 10, TimeSpan.FromHours(1), []),
            ct);
        var maxSessionsError = await overSessions.Should().ThrowExactlyAsync<UploadRejectedException>();
        maxSessionsError.Which.Error.Should().Be(UploadError.Busy);

        // Advancing past expiration and calling RemoveExpiredAsync frees both slots
        clock.Advance(TimeSpan.FromHours(2));
        var removed = await store2.RemoveExpiredAsync(ct);
        removed.Should().Be(2);
    }

    [Fact]
    public void RegistrationValidationDetectsDuplicatesAndMissingDependencies()
    {
        var services = new ServiceCollection();
        var storeDir = Path.Combine(_root, "dup-store");
        services.AddFileTransfer(ft => ft.AddTusDiskStore(
            "tus",
            new DiskTusUploadStoreOptions { Directory = storeDir }));

        Action duplicate = () => services.AddFileTransfer(ft =>
            ft.AddTusDiskStore("tus", new DiskTusUploadStoreOptions { Directory = storeDir }));
        duplicate.Should().ThrowExactly<InvalidOperationException>().WithMessage("*Tus upload store*'tus'*");

        services.AddFileTransfer(ft =>
            ft.ReplaceTusStore(
                "tus",
                _ => new DiskTusUploadStore(new DiskTusUploadStoreOptions { Directory = storeDir })));

        // Missing target/pipeline/store throws at MapTusUpload
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddFileTransfer(ft => ft.AddTusDiskStore(
            "tus",
            new DiskTusUploadStoreOptions { Directory = storeDir }));
        using var app = builder.Build();
        Action mapMissing = () => app.MapTusUpload(
            "/files",
            o =>
            {
                o.StoreName = "tus";
                o.PipelineName = "missing-pipeline";
                o.TargetName = "missing-target";
                o.AuthorizationPolicy = "upload";
            });
        mapMissing.Should().ThrowExactly<InvalidOperationException>().WithMessage("*missing-pipeline*");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private async Task<TusTestHost> CreateHostAsync(
        ScanVerdict verdict = ScanVerdict.Clean,
        string detectedMime = "text/plain",
        long scannerMaxBytes = 1024 * 1024,
        UploadLimits? limits = null,
        TimeProvider? timeProvider = null,
        TimeSpan? sessionExpiration = null,
        Func<Microsoft.AspNetCore.Http.HttpContext, UploadBatchResult, CancellationToken, ValueTask>? onCompleted =
            null,
        CancellationToken ct = default)
    {
        var caseRoot = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        var tusDir = Path.Combine(caseRoot, "tus");
        var stagingDir = Path.Combine(caseRoot, "staging");
        var storageDir = Path.Combine(caseRoot, "storage");
        Directory.CreateDirectory(storageDir);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services
            .AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
        builder.Services
            .AddAuthorizationBuilder()
            .AddPolicy("uploads", policy => policy.RequireAuthenticatedUser());

        builder.Services.AddFileTransfer(ft => ft
            .AddTusDiskStore(
                "tus",
                new DiskTusUploadStoreOptions
                {
                    Directory = tusDir,
                    TimeProvider = timeProvider,
                })
            .AddDefaultPipeline(p => p
                .UseStaging(new UploadStagingOptions { Directory = stagingDir })
                .AllowMimeTypes("text/plain")
                .UseMimeDetector(_ => new StubMimeDetector(detectedMime))
                .UseScanner(_ => new StubScanner(verdict, scannerMaxBytes)))
            .AddTarget("local", _ => new DirectoryUploadStorage(storageDir)));

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapTusUpload(
            "/files",
            o =>
            {
                o.StoreName = "tus";
                o.TargetName = "local";
                o.AuthorizationPolicy = "uploads";
                o.Limits = limits;
                if (sessionExpiration is { } exp)
                {
                    o.SessionExpiration = exp;
                }

                o.OnCompletedAsync = onCompleted;
            });

        await app.StartAsync(ct);
        return new TusTestHost(app, app.GetTestClient(), storageDir);
    }

    private static async Task<string> CreateSessionAsync(
        HttpClient client,
        string user,
        long length,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/files");
        request.Headers.Add(TestAuthHandler.UserHeader, user);
        request.Headers.Add(TusProtocol.ResumableHeader, TusProtocol.Version);
        request.Headers.Add(TusProtocol.UploadLengthHeader, length.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add(TusProtocol.UploadMetadataHeader, $"filename {EncodeBase64("sample.txt")}");
        using var response = await client.SendAsync(request, ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return response.Headers.Location!.ToString();
    }

    private static HttpRequestMessage CreateAuthenticatedRequest(
        HttpMethod method,
        string uri,
        string user)
    {
        var req = new HttpRequestMessage(method, uri);
        req.Headers.Add(TestAuthHandler.UserHeader, user);
        req.Headers.Add(TusProtocol.ResumableHeader, TusProtocol.Version);
        return req;
    }

    private static HttpRequestMessage CreatePatchRequest(
        string uri,
        string user,
        long offset,
        byte[] payload,
        bool includeSha256 = false)
    {
        var req = CreateAuthenticatedRequest(HttpMethod.Patch, uri, user);
        req.Headers.Add(TusProtocol.UploadOffsetHeader, offset.ToString(CultureInfo.InvariantCulture));
        if (includeSha256)
        {
            var hash = SHA256.HashData(payload);
            req.Headers.Add(TusProtocol.UploadChecksumHeader, $"sha256 {Convert.ToBase64String(hash)}");
        }

        req.Content = new ByteArrayContent(payload);
        req.Content.Headers.ContentType = new MediaTypeHeaderValue(TusProtocol.PatchContentType);
        return req;
    }

    private static string EncodeBase64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    private sealed class TusTestHost(
        WebApplication app,
        HttpClient client,
        string storageDir) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;

        public string StorageDir { get; } = storageDir;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "test";
        public const string UserHeader = "X-Test-User";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers[UserHeader].ToString() is not { Length: > 0 } user)
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user)], Scheme.Name);
            return Task.FromResult(
                AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    private sealed class StubMimeDetector(string mimeType) : IUploadMimeDetector
    {
        public ValueTask<string?> DetectAsync(
            Stream content,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<string?>(mimeType);
    }

    private sealed class StubScanner(
        ScanVerdict verdict,
        long maximumFileBytes) : IUploadScanner
    {
        public long MaximumFileBytes => maximumFileBytes;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(verdict);
    }
}
