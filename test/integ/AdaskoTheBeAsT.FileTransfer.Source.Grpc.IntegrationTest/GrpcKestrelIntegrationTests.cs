using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using AdaskoTheBeAsT.FileTransfer.Source.Grpc;
using AdaskoTheBeAsT.FileTransfer.Source.Grpc.V1;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdaskoTheBeAsT.FileTransfer.Source.Grpc.IntegrationTest;

public sealed class GrpcKestrelIntegrationTests
{
    private const string AuthScheme = "TestHeader";
    private const string PolicyName = "GrpcUpload";

    private static readonly byte[] ValidPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [Fact]
    public async Task UploadWithProgressStreamsMultiChunkPngAndCommitsToDiskOverHttp2()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await GrpcKestrelHost.StartAsync(["image/png"], ScanVerdict.Clean, token);
        using var channel = GrpcChannel.ForAddress(host.BaseAddress);
        var client = new FileTransferUpload.FileTransferUploadClient(channel);

        using var call = client.UploadWithProgress(headers: CreateAuthMetadata("alice"), cancellationToken: token);

        await call.RequestStream.WriteAsync(
            new UploadChunkRequest
            {
                Field = new UploadFieldMessage
                {
                    Name = "category",
                    Value = "avatars"
                },
            },
            token);
        await call.RequestStream.WriteAsync(
            new UploadChunkRequest
            {
                Header = new UploadFileHeader
                {
                    FieldName = "file",
                    FileName = "pixel.png",
                    DeclaredLength = ValidPng.Length
                },
            },
            token);
        await call.RequestStream.WriteAsync(
            new UploadChunkRequest
            {
                Data = ByteString.CopyFrom(ValidPng[..25]),
            },
            token);
        await call.RequestStream.WriteAsync(
            new UploadChunkRequest
            {
                Data = ByteString.CopyFrom(ValidPng[25..]),
            },
            token);
        await call.RequestStream.WriteAsync(
            new UploadChunkRequest
            {
                EndFile = new UploadFileEnd(),
            },
            token);
        await call.RequestStream.CompleteAsync();

        var updates = new List<UploadProgressResponse>();
        await foreach (var update in call.ResponseStream.ReadAllAsync(token))
        {
            updates.Add(update);
        }

        updates.Should().Contain(u => u.Stage == nameof(UploadStage.CheckingMime));
        updates.Should().Contain(u => u.Stage == nameof(UploadStage.Scanning));
        updates.Should().Contain(u => u.Stage == nameof(UploadStage.Storing));

        var completed = updates.Last();
        completed.Stage.Should().Be(nameof(UploadStage.Completed));
        completed.Result.Should().NotBeNull();
        completed.Result.Files.Should().ContainSingle();
        completed.Result.Fields.Should().ContainSingle(f => f.Name == "category" && f.Value == "avatars");

        var stored = completed.Result.Files[0];
        stored.MimeType.Should().Be("image/png");
        stored.Length.Should().Be(ValidPng.Length);

        var committedPath = Path.Combine(host.StorageDirectory, stored.StorageId);
        File.Exists(committedPath).Should().BeTrue();
        (await File.ReadAllBytesAsync(committedPath, token)).Should().Equal(ValidPng);
    }

    [Fact]
    public async Task SpoofedPngRejectedByLibmagicReturnsInvalidArgumentWithErrorTrailer()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await GrpcKestrelHost.StartAsync(["image/png"], ScanVerdict.Clean, token);
        using var channel = GrpcChannel.ForAddress(host.BaseAddress);
        var client = new FileTransferUpload.FileTransferUploadClient(channel);

        var fakePng = "<!DOCTYPE html><html><body>not a png</body></html>"u8.ToArray();
        using var call = client.Upload(headers: CreateAuthMetadata("alice"), cancellationToken: token);
        await call.RequestStream.WriteAsync(
            new UploadChunkRequest
            {
                Header = new UploadFileHeader
                {
                    FieldName = "file",
                    FileName = "evil.png",
                    DeclaredLength = fakePng.Length
                },
            },
            token);
        await call.RequestStream.WriteAsync(
            new UploadChunkRequest
            {
                Data = ByteString.CopyFrom(fakePng),
            },
            token);
        await call.RequestStream.WriteAsync(new UploadChunkRequest { EndFile = new UploadFileEnd() }, token);
        await call.RequestStream.CompleteAsync();

        Func<Task> act = async () => await call.ResponseAsync;
        var error = await act.Should().ThrowAsync<RpcException>();
        error.Which.StatusCode.Should().Be(StatusCode.InvalidArgument);
        error.Which.Trailers.GetValue(GrpcUploadStatusMapper.ErrorTrailerKey)
            .Should().Be(nameof(UploadError.MimeNotAllowed));

        Directory.GetFiles(host.StorageDirectory).Should().BeEmpty();
    }

    [Fact]
    public async Task BatchUploadWritesNothingWhenSecondFileFailsLibmagicValidation()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await GrpcKestrelHost.StartAsync(["image/png"], ScanVerdict.Clean, token);
        using var channel = GrpcChannel.ForAddress(host.BaseAddress);
        var client = new FileTransferUpload.FileTransferUploadClient(channel);

        var fakePng = "<html><body>bad second file</body></html>"u8.ToArray();
        using var call = client.Upload(headers: CreateAuthMetadata("alice"), cancellationToken: token);

        await call.RequestStream.WriteAsync(
            new UploadChunkRequest
            {
                Header = new UploadFileHeader
                {
                    FieldName = "file",
                    FileName = "first.png",
                    DeclaredLength = ValidPng.Length
                },
            },
            token);
        await call.RequestStream.WriteAsync(new UploadChunkRequest { Data = ByteString.CopyFrom(ValidPng) }, token);
        await call.RequestStream.WriteAsync(new UploadChunkRequest { EndFile = new UploadFileEnd() }, token);

        await call.RequestStream.WriteAsync(
            new UploadChunkRequest
            {
                Header = new UploadFileHeader
                {
                    FieldName = "file",
                    FileName = "second.png",
                    DeclaredLength = fakePng.Length
                },
            },
            token);
        await call.RequestStream.WriteAsync(new UploadChunkRequest { Data = ByteString.CopyFrom(fakePng) }, token);
        await call.RequestStream.WriteAsync(new UploadChunkRequest { EndFile = new UploadFileEnd() }, token);
        await call.RequestStream.CompleteAsync();

        Func<Task> act = async () => await call.ResponseAsync;
        var error = await act.Should().ThrowAsync<RpcException>();
        error.Which.StatusCode.Should().Be(StatusCode.InvalidArgument);
        error.Which.Trailers.GetValue(GrpcUploadStatusMapper.ErrorTrailerKey)
            .Should().Be(nameof(UploadError.MimeNotAllowed));

        Directory.GetFiles(host.StorageDirectory).Should().BeEmpty();
    }

    [Fact]
    public async Task MalwareVerdictReturnsFailedPreconditionAndWritesNothing()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await GrpcKestrelHost.StartAsync(["image/png"], ScanVerdict.Infected, token);
        using var channel = GrpcChannel.ForAddress(host.BaseAddress);
        var client = new FileTransferUpload.FileTransferUploadClient(channel);

        using var call = client.Upload(headers: CreateAuthMetadata("alice"), cancellationToken: token);
        await call.RequestStream.WriteAsync(
            new UploadChunkRequest
            {
                Header = new UploadFileHeader
                {
                    FieldName = "file",
                    FileName = "infected.png",
                    DeclaredLength = ValidPng.Length
                },
            },
            token);
        await call.RequestStream.WriteAsync(new UploadChunkRequest { Data = ByteString.CopyFrom(ValidPng) }, token);
        await call.RequestStream.WriteAsync(new UploadChunkRequest { EndFile = new UploadFileEnd() }, token);
        await call.RequestStream.CompleteAsync();

        Func<Task> act = async () => await call.ResponseAsync;
        var error = await act.Should().ThrowAsync<RpcException>();
        error.Which.StatusCode.Should().Be(StatusCode.FailedPrecondition);
        error.Which.Trailers.GetValue(GrpcUploadStatusMapper.ErrorTrailerKey)
            .Should().Be(nameof(UploadError.Malware));

        Directory.GetFiles(host.StorageDirectory).Should().BeEmpty();
    }

    private static Metadata CreateAuthMetadata(string userId) => new() { { "x-test-user", userId } };

    private sealed class GrpcKestrelHost : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly string _rootDir;
        public string StorageDirectory { get; }
        public Uri BaseAddress { get; }

        private GrpcKestrelHost(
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

        public static async Task<GrpcKestrelHost> StartAsync(
            string[] allowedMimeTypes,
            ScanVerdict verdict,
            CancellationToken token)
        {
            var root = Path.Combine(Path.GetTempPath(), $"grpc-kestrel-{Guid.NewGuid():N}");
            var stagingDir = Path.Combine(root, "staging");
            var storageDir = Path.Combine(root, "storage");
            Directory.CreateDirectory(stagingDir);
            Directory.CreateDirectory(storageDir);

            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(k => k.Listen(
                IPAddress.Loopback,
                0,
                o => o.Protocols = HttpProtocols.Http2));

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
                        .UseScanner(_ => new FixedVerdictScanner(verdict)))
                .AddDirectoryTarget("disk", storageDir)
                .AddGrpcUploadService(options =>
                {
                    options.PipelineName = "default";
                    options.TargetName = "disk";
                    options.AuthorizationPolicy = PolicyName;
                    options.Limits = UploadLimits.Buffered;
                }));

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapGrpcValidatedUpload();

            await app.StartAsync(token);
            var address = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            return new GrpcKestrelHost(app, root, storageDir, new Uri(address));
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

    private sealed class FixedVerdictScanner(ScanVerdict verdict) : IUploadScanner
    {
        public long MaximumFileBytes => UploadLimits.MaximumFileBytes;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(verdict);
    }

    private sealed class TestHeaderAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("x-test-user", out var values) ||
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
