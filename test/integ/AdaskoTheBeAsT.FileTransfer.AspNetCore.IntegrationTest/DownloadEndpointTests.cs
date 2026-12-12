using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static AdaskoTheBeAsT.FileTransfer.AspNetCore.IntegrationTest.UploadTestAuthentication;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore.IntegrationTest;

public sealed class DownloadEndpointTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "downloads-http-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task MapFileDownloadStreamsFullFileHeadRangesConditionalHeadersAndEnforcesIdorGuard()
    {
        var token = TestContext.Current.CancellationToken;
        var storageDir = Path.Combine(_root, "files");
        var upload = new DirectoryUploadStorage(storageDir);
        var payload = new byte[150_000];
        Random.Shared.NextBytes(payload);
        var storageKey = Guid.NewGuid().ToString("N");
        using (var src = new MemoryStream(payload))
        {
            await upload.StoreAsync(
                new ValidatedUpload(
                    storageKey,
                    new IncomingUpload("file", "report.pdf"),
                    "application/pdf",
                    payload.Length),
                src,
                token);
        }

        var builder = CreateTestBuilder();
        builder.Services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddDirectoryDownloadTarget("disk", storageDir));

        await using var app = builder.Build();
        app.MapFileDownload(
            "/files/{id}",
            new DownloadEndpointOptions
            {
                TargetName = "disk",
                AuthorizationPolicy = "download",
                ResolveFileAsync = (
                    ctx,
                    publicId,
                    _) =>
                {
                    var user = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier);
                    if (publicId == "missing")
                    {
                        return ValueTask.FromResult(DownloadResolution.NotFound());
                    }

                    if (publicId == "secret" && user != "alice")
                    {
                        return ValueTask.FromResult(DownloadResolution.Forbid());
                    }

                    return ValueTask.FromResult(
                        DownloadResolution.Allow(
                            storageKey,
                            fileName: publicId == "evilname" ? "../../evil\r\n.html" : "quarterly report.pdf",
                            contentType: "application/pdf"));
                },
            });

        await app.StartAsync(token);
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Should().ContainSingle().Which) };

        // Anonymous request -> 401
        using (var anon = await http.GetAsync("files/secret", token))
        {
            anon.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        // Bob forbidden by IDOR resolver -> 403
        using (var forbidReq = new HttpRequestMessage(HttpMethod.Get, "files/secret"))
        {
            forbidReq.Headers.Add(UserHeader, "bob");
            using var forbidResp = await http.SendAsync(forbidReq, token);
            forbidResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        // Unknown public ID -> 404
        using (var missingReq = new HttpRequestMessage(HttpMethod.Get, "files/missing"))
        {
            missingReq.Headers.Add(UserHeader, "alice");
            using var missingResp = await http.SendAsync(missingReq, token);
            missingResp.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        // Full GET with security headers & ETag
        string etag;
        using (var getReq = new HttpRequestMessage(HttpMethod.Get, "files/secret"))
        {
            getReq.Headers.Add(UserHeader, "alice");
            using var getResp = await http.SendAsync(getReq, token);
            getResp.StatusCode.Should().Be(HttpStatusCode.OK);
            getResp.Headers.GetValues("X-Content-Type-Options").Should().ContainSingle().Which.Should().Be("nosniff");
            getResp.Headers.CacheControl!.Private.Should().BeTrue();
            getResp.Headers.CacheControl.NoStore.Should().BeTrue();
            getResp.Headers.AcceptRanges.Should().Contain("bytes");
            getResp.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
            getResp.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
            getResp.Content.Headers.ContentLength.Should().Be(payload.Length);
            getResp.Headers.ETag.Should().NotBeNull();
            etag = getResp.Headers.ETag!.ToString();

            var bytes = await getResp.Content.ReadAsByteArrayAsync(token);
            bytes.Should().Equal(payload);
        }

        // HEAD returns metadata with empty body
        using (var headReq = new HttpRequestMessage(HttpMethod.Head, "files/secret"))
        {
            headReq.Headers.Add(UserHeader, "alice");
            using var headResp = await http.SendAsync(headReq, token);
            headResp.StatusCode.Should().Be(HttpStatusCode.OK);
            headResp.Content.Headers.ContentLength.Should().Be(payload.Length);
            (await headResp.Content.ReadAsByteArrayAsync(token)).Should().BeEmpty();
        }

        // If-None-Match matching ETag -> 304 Not Modified
        using (var inmReq = new HttpRequestMessage(HttpMethod.Get, "files/secret"))
        {
            inmReq.Headers.Add(UserHeader, "alice");
            inmReq.Headers.TryAddWithoutValidation("If-None-Match", etag);
            using var inmResp = await http.SendAsync(inmReq, token);
            inmResp.StatusCode.Should().Be(HttpStatusCode.NotModified);
            (await inmResp.Content.ReadAsByteArrayAsync(token)).Should().BeEmpty();
        }

        // If-Match mismatch -> 412 Precondition Failed
        using (var imReq = new HttpRequestMessage(HttpMethod.Get, "files/secret"))
        {
            imReq.Headers.Add(UserHeader, "alice");
            imReq.Headers.TryAddWithoutValidation("If-Match", "\"stale-etag\"");
            using var imResp = await http.SendAsync(imReq, token);
            imResp.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        }

        // Single byte Range -> 206 Partial Content
        using (var rangeReq = new HttpRequestMessage(HttpMethod.Get, "files/secret"))
        {
            rangeReq.Headers.Add(UserHeader, "alice");
            rangeReq.Headers.Range = new RangeHeaderValue(100, 1099);
            using var rangeResp = await http.SendAsync(rangeReq, token);
            rangeResp.StatusCode.Should().Be(HttpStatusCode.PartialContent);
            rangeResp.Content.Headers.ContentLength.Should().Be(1000);
            rangeResp.Content.Headers.ContentRange.Should().Be(new ContentRangeHeaderValue(100, 1099, payload.Length));
            var slice = await rangeResp.Content.ReadAsByteArrayAsync(token);
            slice.Should().Equal(payload[100..1100]);
        }

        // If-Range mismatch -> falls back to 200 OK full payload (RFC 9110)
        using (var ifRangeReq = new HttpRequestMessage(HttpMethod.Get, "files/secret"))
        {
            ifRangeReq.Headers.Add(UserHeader, "alice");
            ifRangeReq.Headers.Range = new RangeHeaderValue(100, 199);
            ifRangeReq.Headers.TryAddWithoutValidation("If-Range", "\"different-etag\"");
            using var ifRangeResp = await http.SendAsync(ifRangeReq, token);
            ifRangeResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var fullBytes = await ifRangeResp.Content.ReadAsByteArrayAsync(token);
            fullBytes.Should().Equal(payload);
        }

        // Out-of-bounds byte range -> 416 with Content-Range: bytes */N
        using (var oobReq = new HttpRequestMessage(HttpMethod.Get, "files/secret"))
        {
            oobReq.Headers.Add(UserHeader, "alice");
            oobReq.Headers.Range = new RangeHeaderValue(payload.Length + 50, null);
            using var oobResp = await http.SendAsync(oobReq, token);
            oobResp.StatusCode.Should().Be(HttpStatusCode.RequestedRangeNotSatisfiable);
            oobResp.Content.Headers.ContentRange.Should().Be(new ContentRangeHeaderValue(payload.Length));
        }

        // Dangerous filename is sanitized in Content-Disposition
        using (var evilReq = new HttpRequestMessage(HttpMethod.Get, "files/evilname"))
        {
            evilReq.Headers.Add(UserHeader, "alice");
            using var evilResp = await http.SendAsync(evilReq, token);
            evilResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var disposition = evilResp.Content.Headers.GetValues("Content-Disposition").Single();
            disposition.Should().StartWith("attachment");
            disposition.Should().NotContain("..").And.NotContain("\r").And.NotContain("\n");
        }
    }

    [Fact]
    public async Task MapFileDownloadValidatesDownloadTargetRegistrationAtStartup()
    {
        var builder = CreateTestBuilder();
        builder.Services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddDirectoryUploadTarget("upload-only", Path.Combine(_root, "up")));

        await using var app = builder.Build();
        Action mapMissing = () => app.MapFileDownload(
            "/files/{id}",
            new DownloadEndpointOptions
            {
                TargetName = "upload-only",
                AuthorizationPolicy = "download",
            });

        mapMissing.Should().ThrowExactly<InvalidOperationException>().WithMessage("*IDownloadStorage*'upload-only'*");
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
            .AddScheme<AuthenticationSchemeOptions, UploadTestAuthentication>(SchemeName, null);
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy("download", policy => policy.RequireAuthenticatedUser());
        return builder;
    }
}
