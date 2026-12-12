using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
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

public sealed class GrpcDownloadIntegrationTests
{
    private const string AuthScheme = "TestHeader";
    private const string PolicyName = "GrpcTransfer";

    [Fact]
    public async Task UploadThenDownloadStreamsFullFileAndByteRangesOverHttp2()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await StartHostAsync(token);
        using var channel = GrpcChannel.ForAddress(host.BaseAddress);
        var client = new FileTransferUpload.FileTransferUploadClient(channel);

        // Upload a 180 KiB text document over gRPC (spans multiple 64 KiB download chunks)
        var payload = new byte[180 * 1024];
        for (var i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)('A' + (i % 26));
        }

        string storageId;
        using (var uploadCall = client.Upload(headers: Auth("alice"), cancellationToken: token))
        {
            await uploadCall.RequestStream.WriteAsync(
                new UploadChunkRequest
                {
                    Header = new UploadFileHeader
                    {
                        FieldName = "file",
                        FileName = "large.txt",
                        DeclaredLength = payload.Length
                    },
                },
                token);
            await uploadCall.RequestStream.WriteAsync(
                new UploadChunkRequest { Data = ByteString.CopyFrom(payload) },
                token);
            await uploadCall.RequestStream.WriteAsync(new UploadChunkRequest { EndFile = new UploadFileEnd() }, token);
            await uploadCall.RequestStream.CompleteAsync();
            var uploaded = await uploadCall.ResponseAsync;
            storageId = uploaded.Files.Should().ContainSingle().Which.StorageId;
        }

        // Full streaming download
        using (var fullCall = client.Download(
                   new DownloadFileRequest { StorageId = storageId },
                   headers: Auth("alice"),
                   cancellationToken: token))
        {
            DownloadFileMetadata? metadata = null;
            using var received = new MemoryStream();
            var chunkCount = 0;
            await foreach (var frame in fullCall.ResponseStream.ReadAllAsync(token))
            {
                if (frame.PayloadCase == DownloadChunkResponse.PayloadOneofCase.Metadata)
                {
                    metadata = frame.Metadata;
                }
                else if (frame.PayloadCase == DownloadChunkResponse.PayloadOneofCase.Data)
                {
                    chunkCount++;
                    frame.Data.WriteTo(received);
                }
            }

            metadata.Should().NotBeNull();
            metadata!.HasLength.Should().BeTrue();
            metadata.Length.Should().Be(payload.Length);
            metadata.SupportsRange.Should().BeTrue();
            metadata.IsPartial.Should().BeFalse();
            metadata.Version.Should().NotBeNullOrWhiteSpace();
            chunkCount.Should().BeGreaterThan(1);
            received.ToArray().Should().Equal(payload);
        }

        // Partial byte-range download
        using (var rangeCall = client.Download(
                   new DownloadFileRequest
                   {
                       StorageId = storageId,
                       HasRange = true,
                       RangeFrom = 1000,
                       HasRangeTo = true,
                       RangeTo = 1999,
                   },
                   headers: Auth("alice"),
                   cancellationToken: token))
        {
            DownloadFileMetadata? metadata = null;
            using var received = new MemoryStream();
            await foreach (var frame in rangeCall.ResponseStream.ReadAllAsync(token))
            {
                if (frame.PayloadCase == DownloadChunkResponse.PayloadOneofCase.Metadata)
                {
                    metadata = frame.Metadata;
                }
                else if (frame.PayloadCase == DownloadChunkResponse.PayloadOneofCase.Data)
                {
                    frame.Data.WriteTo(received);
                }
            }

            metadata.Should().NotBeNull();
            metadata!.IsPartial.Should().BeTrue();
            metadata.Length.Should().Be(1000);
            metadata.RangeFrom.Should().Be(1000);
            metadata.RangeTo.Should().Be(1999);
            metadata.TotalLength.Should().Be(payload.Length);
            received.ToArray().Should().Equal(payload[1000..2000]);
        }

        // Error mappings: NotFound, OutOfRange (416), FailedPrecondition (412), InvalidArgument
        await AssertDownloadErrorAsync(
            client,
            new DownloadFileRequest { StorageId = Guid.NewGuid().ToString("N") },
            StatusCode.NotFound,
            nameof(DownloadError.NotFound),
            token);

        await AssertDownloadErrorAsync(
            client,
            new DownloadFileRequest
            {
                StorageId = storageId,
                HasRange = true,
                RangeFrom = payload.Length + 10
            },
            StatusCode.OutOfRange,
            nameof(DownloadError.RangeNotSatisfiable),
            token);

        await AssertDownloadErrorAsync(
            client,
            new DownloadFileRequest
            {
                StorageId = storageId,
                IfMatch = "\"wrong-etag\""
            },
            StatusCode.FailedPrecondition,
            nameof(DownloadError.PreconditionFailed),
            token);

        await AssertDownloadErrorAsync(
            client,
            new DownloadFileRequest { StorageId = "../escape" },
            StatusCode.InvalidArgument,
            nameof(DownloadError.InvalidRequest),
            token);
    }

    private static async Task AssertDownloadErrorAsync(
        FileTransferUpload.FileTransferUploadClient client,
        DownloadFileRequest request,
        StatusCode expectedStatus,
        string expectedTrailer,
        CancellationToken token)
    {
        using var call = client.Download(request, headers: Auth("alice"), cancellationToken: token);
        Func<Task> read = async () =>
        {
            await foreach (var _ in call.ResponseStream.ReadAllAsync(token))
            {
            }
        };

        var error = await read.Should().ThrowAsync<RpcException>();
        error.Which.StatusCode.Should().Be(expectedStatus);
        error.Which.Trailers.GetValue(GrpcUploadStatusMapper.DownloadErrorTrailerKey).Should().Be(expectedTrailer);
    }

    private static Metadata Auth(string userId) => new() { { "x-test-user", userId } };

    private static async Task<HostHandle> StartHostAsync(CancellationToken token)
    {
        var root = Path.Combine(Path.GetTempPath(), $"grpc-dl-kestrel-{Guid.NewGuid():N}");
        var stagingDir = Path.Combine(root, "staging");
        var storageDir = Path.Combine(root, "storage");
        Directory.CreateDirectory(stagingDir);
        Directory.CreateDirectory(storageDir);

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
            kestrel.Listen(IPAddress.Loopback, 0, o => o.Protocols = HttpProtocols.Http2));

        builder.Services.AddAuthentication(AuthScheme)
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>(AuthScheme, _ => { });
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(PolicyName, policy => policy.RequireAuthenticatedUser());
        builder.Services.AddGrpc();

        builder.Services.AddFileTransfer(ft => ft
            .AddGrpcUploadService(o =>
            {
                o.TargetName = "disk";
                o.DownloadTargetName = "disk";
                o.AuthorizationPolicy = PolicyName;
            })
            .AddDefaultPipeline(p => p
                .UseStaging(new UploadStagingOptions { Directory = stagingDir })
                .AllowMimeTypes("text/plain")
                .UseLibmagicMimeDetector()
                .UseScanner(_ => new CleanScanner()))
            .AddDirectoryTarget("disk", storageDir));

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGrpcValidatedUpload();
        await app.StartAsync(token);

        var address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new HostHandle(app, root, new Uri(address));
    }

    private sealed class HostHandle(
        WebApplication app,
        string root,
        Uri baseAddress) : IAsyncDisposable
    {
        public Uri BaseAddress { get; } = baseAddress;

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private sealed class CleanScanner : IUploadScanner
    {
        public long MaximumFileBytes => 10 * 1024 * 1024;

        public Task<ScanVerdict> ScanAsync(
            Stream content,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(ScanVerdict.Clean);
    }

    private sealed class HeaderAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("x-test-user", out var values) || string.IsNullOrWhiteSpace(values))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, values.ToString())], AuthScheme);
            return Task.FromResult(
                AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), AuthScheme)));
        }
    }
}
