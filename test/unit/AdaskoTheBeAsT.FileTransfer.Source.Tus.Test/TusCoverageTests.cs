using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace AdaskoTheBeAsT.FileTransfer.Source.Tus.Test;

public sealed class TusCoverageTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"ft-tus-cov-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void TusChecksumRejectsEmptyDigest()
    {
        Action createEmpty = () => _ = new TusChecksum("sha256", []);
        createEmpty.Should().ThrowExactly<ArgumentException>();
    }

    [Fact]
    public void TusProtocolTryParseMetadataAndChecksumCoverAllValidationBranches()
    {
        // Empty pair (trailing comma)
        TusProtocol.TryParseMetadata("filename YQ==,", 10, 1024, out _, out _, out _).Should().BeFalse();

        // Key-only pair (valid key with empty value)
        TusProtocol.TryParseMetadata("flag", 10, 1024, out var fn1, out var fld1, out var fields1).Should().BeTrue();
        fn1.Should().Be("upload.bin");
        fld1.Should().Be("file");
        fields1.Should().ContainSingle().Which.Should().Be(new UploadField("flag", string.Empty));

        // Duplicate keys
        TusProtocol.TryParseMetadata("tag YQ==, tag Yg==", 10, 1024, out _, out _, out _).Should().BeFalse();

        // Space inside base64 value
        TusProtocol.TryParseMetadata("tag YQ== Yg==", 10, 1024, out _, out _, out _).Should().BeFalse();

        // Invalid base64
        TusProtocol.TryParseMetadata("tag !!!notbase64!!!", 10, 1024, out _, out _, out _).Should().BeFalse();

        // Decoded value exceeds maxFieldBytes
        var bigValue = Convert.ToBase64String(Encoding.UTF8.GetBytes("0123456789"));
        TusProtocol.TryParseMetadata($"tag {bigValue}", 10, maxFieldBytes: 4, out _, out _, out _).Should().BeFalse();

        // Invalid UTF-8 bytes
        var invalidUtf8 = Convert.ToBase64String([0xFF, 0xFE, 0xFD]);
        TusProtocol.TryParseMetadata($"tag {invalidUtf8}", 10, 1024, out _, out _, out _).Should().BeFalse();

        // Exceeds maxFields
        TusProtocol.TryParseMetadata("a YQ==, b Yg==", maxFields: 1, 1024, out _, out _, out _).Should().BeFalse();

        // Checksum edge cases
        TusProtocol.TryParseChecksum(string.Empty, out _).Should().BeFalse();
        TusProtocol.TryParseChecksum("   ", out _).Should().BeFalse();
        TusProtocol.TryParseChecksum("sha256", out _).Should().BeFalse();
        TusProtocol.TryParseChecksum("sha256 a b", out _).Should().BeFalse();
        TusProtocol.TryParseChecksum("md5 AAAA", out _).Should().BeFalse();
        TusProtocol.TryParseChecksum("sha256 !!!", out _).Should().BeFalse();
        TusProtocol.TryParseChecksum($"sha256 {Convert.ToBase64String([1, 2, 3])}", out _).Should().BeFalse();

        var validHash = SHA256.HashData(Encoding.UTF8.GetBytes("ok"));
        TusProtocol.TryParseChecksum($"sha256 {Convert.ToBase64String(validHash)}", out var parsedChecksum)
            .Should().BeTrue();
        parsedChecksum.Should().NotBeNull();
        parsedChecksum.Algorithm.Should().Be("sha256");
    }

    [Fact]
    public async Task DiskTusUploadStoreCoversOpenReadValidationAppendPreconditionsAndReloadRecoveryAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var storeDir = Path.Combine(_root, "disk-store");
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 4, 1, 12, 0, 0, TimeSpan.Zero));
        var store = new DiskTusUploadStore(
            new DiskTusUploadStoreOptions
            {
                Directory = storeDir,
                TimeProvider = clock,
            });

        // OpenReadAsync: invalid id & unknown/wrong owner
        Func<Task> invalidIdRead = () => store.OpenReadAsync("bad-id", "alice", ct);
        await invalidIdRead.Should().ThrowExactlyAsync<FileNotFoundException>();

        var session = await store.CreateAsync(
            new TusCreateSessionRequest(
                OwnerId: "alice",
                FileName: "a.txt",
                FieldName: "file",
                UploadLength: 10,
                Expiration: TimeSpan.FromMinutes(5),
                Fields: []),
            ct);

        Func<Task> wrongOwnerRead = () => store.OpenReadAsync(session.Id, "bob", ct);
        await wrongOwnerRead.Should().ThrowExactlyAsync<FileNotFoundException>();

        // AppendAsync: wrong owner -> Forbidden
        using (var body = new MemoryStream(Encoding.UTF8.GetBytes("hi")))
        {
            var forbidden = await store.AppendAsync(
                new TusAppendRequest(session.Id, "bob", 0, body, ContentLength: 2, Checksum: null),
                ct);
            forbidden.Status.Should().Be(TusAppendStatus.Forbidden);
        }

        // AppendAsync: ContentLength > remaining -> UploadRejectedException(TooLarge)
        using (var body = new MemoryStream(Encoding.UTF8.GetBytes("01234567890")))
        {
            Func<Task> tooLarge = () => store.AppendAsync(
                new TusAppendRequest(session.Id, "alice", 0, body, ContentLength: 11, Checksum: null),
                ct);
            (await tooLarge.Should().ThrowExactlyAsync<UploadRejectedException>())
                .Which.Error.Should().Be(UploadError.TooLarge);
        }

        // AppendAsync: expired session -> deletes files & returns NotFound
        clock.Advance(TimeSpan.FromMinutes(10));
        using (var body = new MemoryStream(Encoding.UTF8.GetBytes("hi")))
        {
            var expired = await store.AppendAsync(
                new TusAppendRequest(session.Id, "alice", 0, body, ContentLength: 2, Checksum: null),
                ct);
            expired.Status.Should().Be(TusAppendStatus.NotFound);
        }

        // Reload recovery: mismatched session id, expired persisted session, and corrupted metadata JSON
        var reloadDir = Path.Combine(_root, "reload-store");
        Directory.CreateDirectory(reloadDir);

        var mismatchedId = Guid.NewGuid().ToString("N");
        var otherId = Guid.NewGuid().ToString("N");
        await File.WriteAllBytesAsync(Path.Combine(reloadDir, mismatchedId + ".part"), [1, 2], ct);
        var mismatchedSession = new TusUploadSession(
            otherId,
            "alice",
            "m.txt",
            "file",
            2,
            0,
            clock.GetUtcNow(),
            clock.GetUtcNow().AddHours(1),
            []);
        await File.WriteAllTextAsync(
            Path.Combine(reloadDir, mismatchedId + ".meta.json"),
            JsonSerializer.Serialize(mismatchedSession),
            ct);

        var expiredId = Guid.NewGuid().ToString("N");
        await File.WriteAllBytesAsync(Path.Combine(reloadDir, expiredId + ".part"), [1, 2], ct);
        var expiredSession = new TusUploadSession(
            expiredId,
            "alice",
            "e.txt",
            "file",
            2,
            0,
            clock.GetUtcNow().AddHours(-2),
            clock.GetUtcNow().AddHours(-1),
            []);
        await File.WriteAllTextAsync(
            Path.Combine(reloadDir, expiredId + ".meta.json"),
            JsonSerializer.Serialize(expiredSession),
            ct);

        var corruptId = Guid.NewGuid().ToString("N");
        await File.WriteAllBytesAsync(Path.Combine(reloadDir, corruptId + ".part"), [1, 2], ct);
        await File.WriteAllTextAsync(Path.Combine(reloadDir, corruptId + ".meta.json"), "{ not-valid-json", ct);

        await File.WriteAllTextAsync(Path.Combine(reloadDir, "not-a-guid.meta.json"), "{}", ct);
        var orphanId = Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(Path.Combine(reloadDir, orphanId + ".meta.json"), "{}", ct);

        var reloaded = new DiskTusUploadStore(
            new DiskTusUploadStoreOptions
            {
                Directory = reloadDir,
                TimeProvider = clock,
            });
        (await reloaded.GetAsync(mismatchedId, ct)).Should().BeNull();
        (await reloaded.GetAsync(expiredId, ct)).Should().BeNull();
        (await reloaded.GetAsync(corruptId, ct)).Should().BeNull();
        (await reloaded.GetAsync(orphanId, ct)).Should().BeNull();
        File.Exists(Path.Combine(reloadDir, expiredId + ".part")).Should().BeFalse();
    }

    [Fact]
    public async Task TusExtensionsCoverFactoryOverloadNullOptionsInvalidLifetimeAndRootPatternAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        var tusDir = Path.Combine(_root, "ext-tus");
        var stagingDir = Path.Combine(_root, "ext-staging");
        var storageDir = Path.Combine(_root, "ext-storage");

        var mimeMock = new Mock<IUploadMimeDetector>(MockBehavior.Strict);
        var scanMock = new Mock<IUploadScanner>(MockBehavior.Strict);
        scanMock.SetupGet(s => s.MaximumFileBytes).Returns(1024);

        services.AddFileTransfer(ft => ft
            .AddTusDiskStore("factory-ok", _ => new DiskTusUploadStoreOptions { Directory = tusDir })
            .AddTusDiskStore("factory-null", _ => null!)
            .AddDefaultPipeline(p => p
                .UseStaging(new UploadStagingOptions { Directory = stagingDir })
                .AllowMimeTypes("text/plain")
                .UseMimeDetector(_ => mimeMock.Object)
                .UseScanner(_ => scanMock.Object))
            .AddTarget("local", _ => new DirectoryUploadStorage(storageDir)));

        using (var sp = services.BuildServiceProvider(validateScopes: true))
        {
            sp.GetRequiredKeyedService<ITusUploadStore>("factory-ok").Should().BeOfType<DiskTusUploadStore>();
            Action resolveNull = () => _ = sp.GetRequiredKeyedService<ITusUploadStore>("factory-null");
            resolveNull.Should().ThrowExactly<InvalidOperationException>().WithMessage("*returned null*");
        }

        Action invalidLifetime = () => services.AddFileTransfer(ft => ft.AddTusStore(
            "bad-life",
            _ => new Mock<ITusUploadStore>(MockBehavior.Strict).Object,
            (ServiceLifetime)999));
        invalidLifetime.Should().ThrowExactly<ArgumentOutOfRangeException>();

        // MapTusUpload with "/" hits basePattern = "/"
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services
            .AddAuthentication(TusFlexibleAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TusFlexibleAuthHandler>(TusFlexibleAuthHandler.SchemeName, _ => { });
        builder.Services
            .AddAuthorizationBuilder()
            .AddPolicy("uploads", policy => policy.RequireAuthenticatedUser());
        builder.Services.AddFileTransfer(ft => ft
            .AddTusDiskStore("tus", _ => new DiskTusUploadStoreOptions { Directory = tusDir })
            .AddDefaultPipeline(p => p
                .UseStaging(new UploadStagingOptions { Directory = stagingDir })
                .AllowMimeTypes("text/plain")
                .UseMimeDetector(_ => mimeMock.Object)
                .UseScanner(_ => scanMock.Object))
            .AddTarget("local", _ => new DirectoryUploadStorage(storageDir)));

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapTusUpload(
            "/",
            o =>
            {
                o.StoreName = "tus";
                o.TargetName = "local";
                o.AuthorizationPolicy = "uploads";
            });
        await app.StartAsync(ct);
        using var client = app.GetTestClient();
        using var optReq = new HttpRequestMessage(HttpMethod.Options, "/");
        optReq.Headers.Add(TusFlexibleAuthHandler.UserHeader, "alice");
        using var optRes = await client.SendAsync(optReq, ct);
        optRes.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await app.StopAsync(ct);
    }

    [Fact]
    public async Task TusUploadExecutorCoversHeaderValidationAppendFailuresAndReceivingProgressAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var caseRoot = Path.Combine(_root, "exec-cases");
        var tusDir = Path.Combine(caseRoot, "tus");
        var stagingDir = Path.Combine(caseRoot, "staging");
        var storageDir = Path.Combine(caseRoot, "storage");
        Directory.CreateDirectory(storageDir);

        var progressCalls = 0;
        var progress = new TusConfigurableProgress((p, _) =>
        {
            if (p.Stage != UploadStage.Receiving)
            {
                return ValueTask.CompletedTask;
            }

            progressCalls++;
            if (progressCalls == 1)
            {
                return ValueTask.CompletedTask;
            }

            if (progressCalls == 2)
            {
                return YieldAsync();
            }

            return ThrowCanceledAsync();
        });

        var mimeMock = new Mock<IUploadMimeDetector>(MockBehavior.Strict);
        mimeMock.Setup(m => m.DetectAsync(It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.FromResult<string?>("text/plain"));
        var scanMock = new Mock<IUploadScanner>(MockBehavior.Strict);
        scanMock.SetupGet(s => s.MaximumFileBytes).Returns(100);
        scanMock.Setup(s => s.ScanAsync(It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(ScanVerdict.Clean));

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services
            .AddAuthentication(TusFlexibleAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TusFlexibleAuthHandler>(TusFlexibleAuthHandler.SchemeName, _ => { });
        builder.Services
            .AddAuthorizationBuilder()
            .AddPolicy("uploads", policy => policy.RequireAuthenticatedUser());
        builder.Services.AddSingleton<IUploadProgressNotifier>(progress);
        builder.Services.AddFileTransfer(ft => ft
            .AddTusDiskStore("tus", new DiskTusUploadStoreOptions { Directory = tusDir })
            .AddDefaultPipeline(p => p
                .UseStaging(new UploadStagingOptions { Directory = stagingDir })
                .AllowMimeTypes("text/plain")
                .UseMimeDetector(_ => mimeMock.Object)
                .UseScanner(_ => scanMock.Object))
            .AddTarget("local", _ => new DirectoryUploadStorage(storageDir)));

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapTusUpload(
            "/files",
            o =>
            {
                o.StoreName = "tus";
                o.TargetName = "local";
                o.AuthorizationPolicy = "uploads";
                o.Limits = new UploadLimits { MaxFileBytes = 100, MaxBatchBytes = 100 };
            });

        await app.StartAsync(ct);
        using var client = app.GetTestClient();

        // 1. Authenticated user without NameIdentifier claim -> 403 Forbidden
        using (var noIdReq = new HttpRequestMessage(HttpMethod.Post, "/files"))
        {
            noIdReq.Headers.Add(TusFlexibleAuthHandler.NoNameIdHeader, "1");
            noIdReq.Headers.Add(TusProtocol.ResumableHeader, TusProtocol.Version);
            noIdReq.Headers.Add(TusProtocol.UploadLengthHeader, "5");
            using var res = await client.SendAsync(noIdReq, ct);
            res.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        // 2. Invalid / zero Upload-Length -> 400 BadRequest
        using (var badLenReq = CreateAuthRequest(HttpMethod.Post, "/files", "alice"))
        {
            badLenReq.Headers.Add(TusProtocol.UploadLengthHeader, "0");
            using var res = await client.SendAsync(badLenReq, ct);
            res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        // 3. Oversized Upload-Length -> 413 PayloadTooLarge
        using (var tooBigReq = CreateAuthRequest(HttpMethod.Post, "/files", "alice"))
        {
            tooBigReq.Headers.Add(TusProtocol.UploadLengthHeader, "101");
            using var res = await client.SendAsync(tooBigReq, ct);
            res.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        }

        // 4. Invalid Upload-Metadata -> 400 BadRequest
        using (var badMetaReq = CreateAuthRequest(HttpMethod.Post, "/files", "alice"))
        {
            badMetaReq.Headers.Add(TusProtocol.UploadLengthHeader, "5");
            badMetaReq.Headers.Add(TusProtocol.UploadMetadataHeader, "filename !!!");
            using var res = await client.SendAsync(badMetaReq, ct);
            res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        // Create a valid session as alice
        string location;
        using (var createReq = CreateAuthRequest(HttpMethod.Post, "/files", "alice"))
        {
            createReq.Headers.Add(TusProtocol.UploadLengthHeader, "10");
            createReq.Headers.Add(
                TusProtocol.UploadMetadataHeader,
                $"filename {Convert.ToBase64String(Encoding.UTF8.GetBytes("test.txt"))}");
            using var res = await client.SendAsync(createReq, ct);
            res.StatusCode.Should().Be(HttpStatusCode.Created);
            location = res.Headers.Location!.ToString();
        }

        // 5. PATCH wrong Content-Type -> 415 UnsupportedMediaType
        using (var badCtReq = CreateAuthRequest(HttpMethod.Patch, location, "alice"))
        {
            badCtReq.Headers.Add(TusProtocol.UploadOffsetHeader, "0");
            badCtReq.Content = new ByteArrayContent([1, 2]);
            badCtReq.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            using var res = await client.SendAsync(badCtReq, ct);
            res.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
        }

        // 6. PATCH invalid Upload-Offset -> 400 BadRequest
        using (var badOffsetReq = CreateAuthRequest(HttpMethod.Patch, location, "alice"))
        {
            badOffsetReq.Headers.Add(TusProtocol.UploadOffsetHeader, "not-a-number");
            badOffsetReq.Content = new ByteArrayContent([1, 2]);
            badOffsetReq.Content.Headers.ContentType = new MediaTypeHeaderValue(TusProtocol.PatchContentType);
            using var res = await client.SendAsync(badOffsetReq, ct);
            res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        // 7. PATCH missing session -> 404 NotFound (MapAppendFailure NotFound)
        using (var missingPatch = CreateAuthRequest(HttpMethod.Patch, $"/files/{Guid.NewGuid():N}", "alice"))
        {
            missingPatch.Headers.Add(TusProtocol.UploadOffsetHeader, "0");
            missingPatch.Content = new ByteArrayContent([1, 2]);
            missingPatch.Content.Headers.ContentType = new MediaTypeHeaderValue(TusProtocol.PatchContentType);
            using var res = await client.SendAsync(missingPatch, ct);
            res.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        // 8. PATCH wrong owner -> 403 Forbidden (MapAppendFailure Forbidden)
        using (var wrongOwnerPatch = CreateAuthRequest(HttpMethod.Patch, location, "bob"))
        {
            wrongOwnerPatch.Headers.Add(TusProtocol.UploadOffsetHeader, "0");
            wrongOwnerPatch.Content = new ByteArrayContent([1, 2]);
            wrongOwnerPatch.Content.Headers.ContentType = new MediaTypeHeaderValue(TusProtocol.PatchContentType);
            using var res = await client.SendAsync(wrongOwnerPatch, ct);
            res.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        await app.StopAsync(ct);

        // 9. Cover TusReceivingProgress AND MapAppendFailure TOCTOU NotFound / Forbidden branches
        var mockStore = new Mock<ITusUploadStore>(MockBehavior.Strict);
        var sessId = Guid.NewGuid().ToString("N");
        var mockSession = new TusUploadSession(
            sessId,
            "alice",
            "p.txt",
            "file",
            100,
            0,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow.AddMinutes(10),
            []);
        var appendCall = 0;
        mockStore.Setup(s => s.GetAsync(sessId, It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<TusUploadSession?>(mockSession));
        mockStore.Setup(s => s.AppendAsync(It.IsAny<TusAppendRequest>(), It.IsAny<CancellationToken>()))
            .Returns((TusAppendRequest req, CancellationToken _) =>
            {
                appendCall++;
                if (appendCall == 1)
                {
                    req.Progress.Should().NotBeNull();
                    req.Progress.Report(0);  // 0% -> sync ValueTask
                    req.Progress.Report(0);   // duplicate 0% -> early return
                    req.Progress.Report(50);  // 50% -> async YieldAsync
                    req.Progress.Report(90);  // 90% -> async OperationCanceledException swallowed
                    var updated = mockSession with { UploadOffset = 50 };
                    return Task.FromResult(new TusAppendResult(TusAppendStatus.Appended, 50, updated));
                }

                if (appendCall == 2)
                {
                    return Task.FromResult(new TusAppendResult(TusAppendStatus.NotFound));
                }

                return Task.FromResult(new TusAppendResult(TusAppendStatus.Forbidden));
            });

        var builder2 = WebApplication.CreateBuilder();
        builder2.WebHost.UseTestServer();
        builder2.Services
            .AddAuthentication(TusFlexibleAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TusFlexibleAuthHandler>(TusFlexibleAuthHandler.SchemeName, _ => { });
        builder2.Services
            .AddAuthorizationBuilder()
            .AddPolicy("uploads", policy => policy.RequireAuthenticatedUser());
        builder2.Services.AddSingleton<IUploadProgressNotifier>(progress);
        builder2.Services.AddFileTransfer(ft => ft
            .AddTusStore("tus", _ => mockStore.Object)
            .AddDefaultPipeline(p => p
                .UseStaging(new UploadStagingOptions { Directory = Path.Combine(caseRoot, "staging2") })
                .AllowMimeTypes("text/plain")
                .UseMimeDetector(_ => mimeMock.Object)
                .UseScanner(_ => scanMock.Object))
            .AddTarget("local", _ => new DirectoryUploadStorage(storageDir)));

        await using var app2 = builder2.Build();
        app2.UseAuthentication();
        app2.UseAuthorization();
        app2.MapTusUpload(
            "/files",
            o =>
            {
                o.StoreName = "tus";
                o.TargetName = "local";
                o.AuthorizationPolicy = "uploads";
            });
        await app2.StartAsync(ct);
        using var client2 = app2.GetTestClient();
        using (var patchReq = CreateAuthRequest(HttpMethod.Patch, $"/files/{sessId}", "alice"))
        {
            patchReq.Headers.Add(TusProtocol.UploadOffsetHeader, "0");
            patchReq.Headers.Add("X-Upload-Id", Guid.NewGuid().ToString("D"));
            patchReq.Content = new ByteArrayContent(new byte[50]);
            patchReq.Content.Headers.ContentType = new MediaTypeHeaderValue(TusProtocol.PatchContentType);
            using var res = await client2.SendAsync(patchReq, ct);
            res.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        using (var patchNotFound = CreateAuthRequest(HttpMethod.Patch, $"/files/{sessId}", "alice"))
        {
            patchNotFound.Headers.Add(TusProtocol.UploadOffsetHeader, "0");
            patchNotFound.Content = new ByteArrayContent([1]);
            patchNotFound.Content.Headers.ContentType = new MediaTypeHeaderValue(TusProtocol.PatchContentType);
            using var res = await client2.SendAsync(patchNotFound, ct);
            res.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        using (var patchForbidden = CreateAuthRequest(HttpMethod.Patch, $"/files/{sessId}", "alice"))
        {
            patchForbidden.Headers.Add(TusProtocol.UploadOffsetHeader, "0");
            patchForbidden.Content = new ByteArrayContent([1]);
            patchForbidden.Content.Headers.ContentType = new MediaTypeHeaderValue(TusProtocol.PatchContentType);
            using var res = await client2.SendAsync(patchForbidden, ct);
            res.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        await app2.StopAsync(ct);
        progress.Reported.Should().Contain(p => p.Stage == UploadStage.Receiving);
    }

    private static HttpRequestMessage CreateAuthRequest(
        HttpMethod method,
        string uri,
        string user)
    {
        var req = new HttpRequestMessage(method, uri);
        req.Headers.Add(TusFlexibleAuthHandler.UserHeader, user);
        req.Headers.Add(TusProtocol.ResumableHeader, TusProtocol.Version);
        return req;
    }

    private static async ValueTask YieldAsync() => await Task.Yield();

    private static async ValueTask ThrowCanceledAsync()
    {
        await Task.Yield();
        throw new OperationCanceledException();
    }
}
