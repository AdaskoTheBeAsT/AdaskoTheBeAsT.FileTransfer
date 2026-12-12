using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using AdaskoTheBeAsT.FileTransfer.Source.Tus;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdaskoTheBeAsT.FileTransfer.Source.Tus.IntegrationTest;

public sealed class TusKestrelIntegrationTests
{
    private const string AuthScheme = "TestHeader";
    private const string PolicyName = "TusUpload";

    private static readonly byte[] ValidPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [Fact]
    public async Task ResumableMultiChunkPngUploadWithChecksumCommitsVerifiedFileOverKestrel()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await TusKestrelHost.StartAsync(["image/png"], token);
        using var client = host.CreateClient("alice");

        using var optionsReq = new HttpRequestMessage(HttpMethod.Options, "/uploads/tus");
        using var optionsResp = await client.SendAsync(optionsReq, token);
        optionsResp.StatusCode.Should().Be(HttpStatusCode.NoContent);
        optionsResp.Headers.GetValues(TusProtocol.VersionHeader).Single().Should().Be(TusProtocol.Version);

        using var createReq = new HttpRequestMessage(HttpMethod.Post, "/uploads/tus");
        createReq.Headers.Add(TusProtocol.ResumableHeader, TusProtocol.Version);
        createReq.Headers.Add(TusProtocol.UploadLengthHeader, ValidPng.Length.ToString(CultureInfo.InvariantCulture));
        createReq.Headers.Add(
            TusProtocol.UploadMetadataHeader,
            $"filename {Convert.ToBase64String(Encoding.UTF8.GetBytes("pixel.png"))},folder {Convert.ToBase64String(Encoding.UTF8.GetBytes("avatars"))}");

        using var createResp = await client.SendAsync(createReq, token);
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var uploadUrl = createResp.Headers.Location!.ToString();

        var split = 25;
        var part1 = ValidPng[..split];
        var part2 = ValidPng[split..];

        using (var patch1 = CreatePatchRequest(uploadUrl, 0, part1))
        using (var resp1 = await client.SendAsync(patch1, token))
        {
            resp1.StatusCode.Should().Be(HttpStatusCode.NoContent);
            resp1.Headers.GetValues(TusProtocol.UploadOffsetHeader).Single()
                .Should().Be(split.ToString(CultureInfo.InvariantCulture));
        }

        using (var headReq = new HttpRequestMessage(HttpMethod.Head, uploadUrl))
        {
            headReq.Headers.Add(TusProtocol.ResumableHeader, TusProtocol.Version);
            using var headResp = await client.SendAsync(headReq, token);
            headResp.StatusCode.Should().Be(HttpStatusCode.OK);
            headResp.Headers.GetValues(TusProtocol.UploadOffsetHeader).Single()
                .Should().Be(split.ToString(CultureInfo.InvariantCulture));
            headResp.Headers.GetValues(TusProtocol.UploadLengthHeader).Single()
                .Should().Be(ValidPng.Length.ToString(CultureInfo.InvariantCulture));
        }

        string storageId;
        using (var patch2 = CreatePatchRequest(uploadUrl, split, part2))
        using (var resp2 = await client.SendAsync(patch2, token))
        {
            resp2.StatusCode.Should().Be(HttpStatusCode.NoContent);
            resp2.Headers.GetValues(TusProtocol.UploadOffsetHeader).Single()
                .Should().Be(ValidPng.Length.ToString(CultureInfo.InvariantCulture));
            resp2.Headers.GetValues(TusProtocol.MimeTypeHeader).Single().Should().Be("image/png");
            storageId = resp2.Headers.GetValues(TusProtocol.StorageIdHeader).Single();
        }

        var committedPath = Path.Combine(host.StorageDirectory, storageId);
        File.Exists(committedPath).Should().BeTrue();
        (await File.ReadAllBytesAsync(committedPath, token)).Should().Equal(ValidPng);
    }

    [Fact]
    public async Task SpoofedPngIsRejectedByLibmagicAtFinalPatchAndWritesNothingToStorage()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await TusKestrelHost.StartAsync(["image/png"], token);
        using var client = host.CreateClient("alice");

        var fakePng = "<!DOCTYPE html><html><body>not a png</body></html>"u8.ToArray();

        using var createReq = new HttpRequestMessage(HttpMethod.Post, "/uploads/tus");
        createReq.Headers.Add(TusProtocol.ResumableHeader, TusProtocol.Version);
        createReq.Headers.Add(TusProtocol.UploadLengthHeader, fakePng.Length.ToString(CultureInfo.InvariantCulture));
        createReq.Headers.Add(
            TusProtocol.UploadMetadataHeader,
            $"filename {Convert.ToBase64String(Encoding.UTF8.GetBytes("evil.png"))}");
        using var createResp = await client.SendAsync(createReq, token);
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var uploadUrl = createResp.Headers.Location!.ToString();

        using var patchReq = CreatePatchRequest(uploadUrl, 0, fakePng);
        using var patchResp = await client.SendAsync(patchReq, token);
        patchResp.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);

        Directory.GetFiles(host.StorageDirectory).Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteTerminatesInProgressUploadOverKestrel()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await TusKestrelHost.StartAsync(["image/png"], token);
        using var client = host.CreateClient("alice");

        using var createReq = new HttpRequestMessage(HttpMethod.Post, "/uploads/tus");
        createReq.Headers.Add(TusProtocol.ResumableHeader, TusProtocol.Version);
        createReq.Headers.Add(TusProtocol.UploadLengthHeader, ValidPng.Length.ToString(CultureInfo.InvariantCulture));
        using var createResp = await client.SendAsync(createReq, token);
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var uploadUrl = createResp.Headers.Location!.ToString();

        using (var patchReq = CreatePatchRequest(uploadUrl, 0, ValidPng[..16]))
        using (var patchResp = await client.SendAsync(patchReq, token))
        {
            patchResp.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        using (var delReq = new HttpRequestMessage(HttpMethod.Delete, uploadUrl))
        {
            delReq.Headers.Add(TusProtocol.ResumableHeader, TusProtocol.Version);
            using var delResp = await client.SendAsync(delReq, token);
            delResp.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        using (var headReq = new HttpRequestMessage(HttpMethod.Head, uploadUrl))
        {
            headReq.Headers.Add(TusProtocol.ResumableHeader, TusProtocol.Version);
            using var headResp = await client.SendAsync(headReq, token);
            headResp.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        Directory.GetFiles(host.StorageDirectory).Should().BeEmpty();
    }

    [Fact]
    public async Task UnauthenticatedAndCrossUserRequestsAreBlocked()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await TusKestrelHost.StartAsync(["image/png"], token);
        using var anonymous = host.CreateClient(userId: null);
        using var alice = host.CreateClient("alice");
        using var bob = host.CreateClient("bob");

        using (var anonCreate = new HttpRequestMessage(HttpMethod.Post, "/uploads/tus"))
        {
            anonCreate.Headers.Add(TusProtocol.ResumableHeader, TusProtocol.Version);
            anonCreate.Headers.Add(TusProtocol.UploadLengthHeader, "10");
            using var anonResp = await anonymous.SendAsync(anonCreate, token);
            anonResp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        using var createReq = new HttpRequestMessage(HttpMethod.Post, "/uploads/tus");
        createReq.Headers.Add(TusProtocol.ResumableHeader, TusProtocol.Version);
        createReq.Headers.Add(TusProtocol.UploadLengthHeader, ValidPng.Length.ToString(CultureInfo.InvariantCulture));
        using var createResp = await alice.SendAsync(createReq, token);
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var uploadUrl = createResp.Headers.Location!.ToString();

        using var bobHead = new HttpRequestMessage(HttpMethod.Head, uploadUrl);
        bobHead.Headers.Add(TusProtocol.ResumableHeader, TusProtocol.Version);
        using var bobResp = await bob.SendAsync(bobHead, token);
        bobResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private static HttpRequestMessage CreatePatchRequest(
        string url,
        long offset,
        byte[] chunk)
    {
        var req = new HttpRequestMessage(HttpMethod.Patch, url)
        {
            Content = new ByteArrayContent(chunk),
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue(TusProtocol.PatchContentType);
        req.Headers.Add(TusProtocol.ResumableHeader, TusProtocol.Version);
        req.Headers.Add(TusProtocol.UploadOffsetHeader, offset.ToString(CultureInfo.InvariantCulture));
        req.Headers.Add(TusProtocol.UploadChecksumHeader, $"sha256 {Convert.ToBase64String(SHA256.HashData(chunk))}");
        return req;
    }

    private sealed class TusKestrelHost : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly string _rootDir;
        public string StorageDirectory { get; }
        public Uri BaseAddress { get; }

        private TusKestrelHost(
            WebApplication app,
            string rootDir,
            string storageDirectory,
            Uri baseAddress)
        {
            _app = app;
            _rootDir = rootDir;
            StorageDirectory = storageDirectory;
            BaseAddress = baseAddress;
        }

        public HttpClient CreateClient(string? userId)
        {
            var client = new HttpClient { BaseAddress = BaseAddress };
            if (userId is not null)
            {
                client.DefaultRequestHeaders.Add("X-Test-User", userId);
            }

            return client;
        }

        public static async Task<TusKestrelHost> StartAsync(
            string[] allowedMimeTypes,
            CancellationToken token)
        {
            var root = Path.Combine(Path.GetTempPath(), $"tus-kestrel-{Guid.NewGuid():N}");
            var stagingDir = Path.Combine(root, "staging");
            var tusDir = Path.Combine(root, "tus");
            var storageDir = Path.Combine(root, "storage");
            Directory.CreateDirectory(stagingDir);
            Directory.CreateDirectory(tusDir);
            Directory.CreateDirectory(storageDir);

            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(k => k.Listen(
                IPAddress.Loopback,
                0,
                o => o.Protocols = HttpProtocols.Http1));

            builder.Services
                .AddAuthentication(AuthScheme)
                .AddScheme<AuthenticationSchemeOptions, TestHeaderAuthHandler>(AuthScheme, _ => { });
            builder.Services.AddAuthorizationBuilder()
                .AddPolicy(PolicyName, p => p.RequireAuthenticatedUser());

            builder.Services.AddFileTransfer(ft => ft
                .AddStaging(
                    "default",
                    new UploadStagingOptions
                    {
                        Directory = stagingDir,
                        ByteBudget = 128 * 1024 * 1024,
                        MaxConcurrent = 4,
                    })
                .AddPipeline(
                    "default",
                    p => p
                        .UseStaging("default")
                        .AllowMimeTypes(allowedMimeTypes)
                        .UseLibmagicMimeDetector()
                        .UseScanner(_ => new CleanScanner()))
                .AddDirectoryTarget("disk", storageDir)
                .AddTusDiskStore(
                    "tus-disk",
                    new DiskTusUploadStoreOptions
                    {
                        Directory = tusDir,
                        ByteBudget = 64 * 1024 * 1024,
                        MaxConcurrentSessions = 16,
                    }));

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapTusUpload(
                "/uploads/tus",
                options =>
                {
                    options.StoreName = "tus-disk";
                    options.PipelineName = "default";
                    options.TargetName = "disk";
                    options.AuthorizationPolicy = PolicyName;
                    options.Limits = UploadLimits.Buffered;
                });

            await app.StartAsync(token);
            var address = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            return new TusKestrelHost(app, root, storageDir, new Uri(address));
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            if (Directory.Exists(_rootDir))
            {
                Directory.Delete(_rootDir, recursive: true);
            }
        }
    }

    private sealed class CleanScanner : IUploadScanner
    {
        public long MaximumFileBytes => UploadLimits.MaximumFileBytes;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(ScanVerdict.Clean);
    }

    private sealed class TestHeaderAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-User", out var values) ||
                string.IsNullOrWhiteSpace(values.FirstOrDefault()))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, values.First()!)], Scheme.Name);
            var principal = new ClaimsPrincipal(identity);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }
    }
}
