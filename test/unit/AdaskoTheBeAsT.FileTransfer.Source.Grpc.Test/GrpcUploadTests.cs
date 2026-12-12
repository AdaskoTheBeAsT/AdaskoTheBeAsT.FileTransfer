using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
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

namespace AdaskoTheBeAsT.FileTransfer.Source.Grpc.Test;

public sealed class GrpcUploadTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ft-grpc-test-{Guid.NewGuid():N}");

    [Fact]
    public async Task TurnkeyServiceUploadStoresMultipleFilesAndMetadataFieldsOverHttp2()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await CreateHostAsync(ct: ct);
        var client = new FileTransferUpload.FileTransferUploadClient(host.Channel);

        var file1 = Encoding.UTF8.GetBytes("first grpc file payload");
        var file2 = Encoding.UTF8.GetBytes("second grpc file payload");

        using var call = client.Upload(headers: CreateAuthMetadata("alice"), cancellationToken: ct);
        await call.RequestStream.WriteAsync(
            new UploadChunkRequest
            {
                Field = new UploadFieldMessage
                {
                    Name = "tenant",
                    Value = "acme"
                },
            },
            ct);
        await call.RequestStream.WriteAsync(
            new UploadChunkRequest
            {
                Header = new UploadFileHeader
                {
                    FieldName = "docs",
                    FileName = "one.txt",
                    DeclaredLength = file1.Length
                },
            },
            ct);
        await call.RequestStream.WriteAsync(new UploadChunkRequest { Data = ByteString.CopyFrom(file1, 0, 10) }, ct);
        await call.RequestStream.WriteAsync(
            new UploadChunkRequest { Data = ByteString.CopyFrom(file1, 10, file1.Length - 10) },
            ct);
        await call.RequestStream.WriteAsync(new UploadChunkRequest { EndFile = new UploadFileEnd() }, ct);

        await call.RequestStream.WriteAsync(
            new UploadChunkRequest
            {
                Header = new UploadFileHeader
                {
                    FieldName = "docs",
                    FileName = "two.txt"
                },
            },
            ct);
        await call.RequestStream.WriteAsync(new UploadChunkRequest { Data = ByteString.CopyFrom(file2) }, ct);
        await call.RequestStream.CompleteAsync();

        var response = await call.ResponseAsync;
        response.Files.Should().HaveCount(2);
        response.Files[0].FileName.Should().Be("one.txt");
        response.Files[0].FieldName.Should().Be("docs");
        response.Files[0].MimeType.Should().Be("text/plain");
        response.Files[0].Length.Should().Be(file1.Length);
        response.Files[1].FileName.Should().Be("two.txt");
        response.Files[1].Length.Should().Be(file2.Length);

        var field = response.Fields.Should().ContainSingle().Which;
        field.Name.Should().Be("tenant");
        field.Value.Should().Be("acme");

        (await File.ReadAllBytesAsync(Path.Combine(host.StorageDir, response.Files[0].StorageId), ct)).Should()
            .Equal(file1);
        (await File.ReadAllBytesAsync(Path.Combine(host.StorageDir, response.Files[1].StorageId), ct)).Should()
            .Equal(file2);
    }

    [Fact]
    public async Task TurnkeyServiceUploadWithProgressStreamsStagesAndFinalBatchResult()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await CreateHostAsync(ct: ct);
        var client = new FileTransferUpload.FileTransferUploadClient(host.Channel);
        var payload = Encoding.UTF8.GetBytes("bidirectional progress streaming test");

        using var call = client.UploadWithProgress(headers: CreateAuthMetadata("alice"), cancellationToken: ct);
        await call.RequestStream.WriteAsync(
            new UploadChunkRequest
            {
                Header = new UploadFileHeader
                {
                    FieldName = "file",
                    FileName = "progress.txt",
                    DeclaredLength = payload.Length
                },
            },
            ct);
        await call.RequestStream.WriteAsync(new UploadChunkRequest { Data = ByteString.CopyFrom(payload) }, ct);
        await call.RequestStream.CompleteAsync();

        var updates = new List<UploadProgressResponse>();
        await foreach (var update in call.ResponseStream.ReadAllAsync(ct))
        {
            updates.Add(update);
        }

        updates.Select(u => u.Stage).Should().Contain(UploadStage.Receiving.ToString());
        updates.Select(u => u.Stage).Should().Contain(UploadStage.CheckingMime.ToString());
        updates.Select(u => u.Stage).Should().Contain(UploadStage.Scanning.ToString());
        updates.Select(u => u.Stage).Should().Contain(UploadStage.Storing.ToString());

        var final = updates.Last();
        final.Stage.Should().Be(UploadStage.Completed.ToString());
        final.Result.Should().NotBeNull();
        var stored = final.Result.Files.Should().ContainSingle().Which;
        stored.FileName.Should().Be("progress.txt");
        stored.Length.Should().Be(payload.Length);
    }

    [Theory]
    [InlineData(ScanVerdict.Infected, "text/plain", 1024, StatusCode.FailedPrecondition, nameof(UploadError.Malware))]
    [InlineData(
        ScanVerdict.Unavailable,
        "text/plain",
        1024,
        StatusCode.Unavailable,
        nameof(UploadError.ScannerUnavailable))]
    [InlineData(
        ScanVerdict.Clean,
        "application/octet-stream",
        1024,
        StatusCode.InvalidArgument,
        nameof(UploadError.MimeNotAllowed))]
    [InlineData(ScanVerdict.Clean, "text/plain", 4, StatusCode.ResourceExhausted, nameof(UploadError.TooLarge))]
    public async Task TurnkeyServiceMapsPipelineRejectionsToStatusCodesAndTrailers(
        ScanVerdict verdict,
        string detectedMime,
        long maxFileBytes,
        StatusCode expectedStatus,
        string expectedTrailer)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await CreateHostAsync(
            verdict: verdict,
            detectedMime: detectedMime,
            limits: new UploadLimits
            {
                MaxFileBytes = maxFileBytes,
                MaxBatchBytes = Math.Max(maxFileBytes, 1024)
            },
            ct: ct);
        var client = new FileTransferUpload.FileTransferUploadClient(host.Channel);

        using var call = client.Upload(headers: CreateAuthMetadata("alice"), cancellationToken: ct);
        await call.RequestStream.WriteAsync(
            new UploadChunkRequest
            {
                Header = new UploadFileHeader
                {
                    FieldName = "file",
                    FileName = "rejected.txt"
                },
            },
            ct);
        await call.RequestStream.WriteAsync(
            new UploadChunkRequest
            {
                Data = ByteString.CopyFromUtf8("0123456789"),
            },
            ct);
        await call.RequestStream.CompleteAsync();

        Func<Task> act = async () => _ = await call.ResponseAsync;
        var ex = await act.Should().ThrowExactlyAsync<RpcException>();
        ex.Which.StatusCode.Should().Be(expectedStatus);
        ex.Which.Trailers.GetValue(GrpcUploadStatusMapper.ErrorTrailerKey).Should().Be(expectedTrailer);
        Directory.EnumerateFiles(host.StorageDir).Should().BeEmpty();
    }

    [Fact]
    public async Task TurnkeyServiceEnforcesAuthorizationPolicy()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await CreateHostAsync(ct: ct);
        var client = new FileTransferUpload.FileTransferUploadClient(host.Channel);

        using var call = client.Upload(cancellationToken: ct);
        await call.RequestStream.WriteAsync(
            new UploadChunkRequest
            {
                Header = new UploadFileHeader
                {
                    FieldName = "file",
                    FileName = "unauth.txt"
                },
            },
            ct);
        await call.RequestStream.CompleteAsync();

        Func<Task> act = async () => _ = await call.ResponseAsync;
        var ex = await act.Should().ThrowExactlyAsync<RpcException>();
        ex.Which.StatusCode.Should().Be(StatusCode.Unauthenticated);
    }

    [Fact]
    public async Task CustomProtoExecutorStreamsCustomMessagesAndEnforcesFrameInvariants()
    {
        var ct = TestContext.Current.CancellationToken;
        var caseRoot = Path.Combine(_root, "custom-proto");
        var stagingDir = Path.Combine(caseRoot, "staging");
        var storageDir = Path.Combine(caseRoot, "storage");
        Directory.CreateDirectory(storageDir);

        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddGrpcUploads()
            .AddDefaultPipeline(p => p
                .UseStaging(new UploadStagingOptions { Directory = stagingDir })
                .AllowMimeTypes("text/plain")
                .UseMimeDetector(_ => new StubMimeDetector("text/plain"))
                .UseScanner(_ => new StubScanner(ScanVerdict.Clean, 1024)))
            .AddTarget("local", _ => new DirectoryUploadStorage(storageDir)));

        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var executor = scope.ServiceProvider.GetRequiredService<IGrpcUploadExecutor>();
        var options = new GrpcUploadExecutionOptions { TargetName = "local" };

        // Happy path with bring-your-own message type
        var payload = Encoding.UTF8.GetBytes("custom-proto-body");
        var goodStream = new InMemoryStreamReader<CustomFrame>(
        [
            new CustomFrame(Field: new UploadField("source", "custom-proto")),
            new CustomFrame(FileName: "custom.txt", DeclaredLength: payload.Length),
            new CustomFrame(Chunk: payload),
        ]);

        var batch = await executor.ExecuteAsync(goodStream, options, MapCustomFrame, cancellationToken: ct);
        batch.Files.Should().ContainSingle().Which.File.Original.FileName.Should().Be("custom.txt");
        batch.Fields.Should().ContainSingle().Which.Should().Be(new UploadField("source", "custom-proto"));

        // Data before header -> InvalidUpload
        var noHeader = new InMemoryStreamReader<CustomFrame>([new CustomFrame(Chunk: [1, 2, 3])]);
        var noHeaderErr = await FluentActions.Awaiting(() => executor.ExecuteAsync(
                noHeader,
                options,
                MapCustomFrame,
                cancellationToken: ct))
            .Should().ThrowExactlyAsync<UploadRejectedException>();
        noHeaderErr.Which.Error.Should().Be(UploadError.InvalidUpload);

        // Declared length mismatch -> InvalidUpload
        var truncated = new InMemoryStreamReader<CustomFrame>(
        [
            new CustomFrame(FileName: "short.txt", DeclaredLength: 10),
            new CustomFrame(Chunk: [1, 2, 3]),
        ]);
        var truncErr = await FluentActions.Awaiting(() => executor.ExecuteAsync(
                truncated,
                options,
                MapCustomFrame,
                cancellationToken: ct))
            .Should().ThrowExactlyAsync<UploadRejectedException>();
        truncErr.Which.Error.Should().Be(UploadError.InvalidUpload);

        // Declared length > MaxFileBytes -> TooLarge
        var declaredTooBig = new InMemoryStreamReader<CustomFrame>(
        [
            new CustomFrame(FileName: "huge.txt", DeclaredLength: 5000),
        ]);
        var tooBigErr = await FluentActions.Awaiting(() => executor.ExecuteAsync(
                declaredTooBig,
                options,
                MapCustomFrame,
                cancellationToken: ct))
            .Should().ThrowExactlyAsync<UploadRejectedException>();
        tooBigErr.Which.Error.Should().Be(UploadError.TooLarge);
    }

    [Fact]
    public void MapGrpcValidatedUploadValidatesMissingRegistrationsAtStartup()
    {
        // Missing AddGrpcUploadService
        var builder1 = WebApplication.CreateBuilder();
        using var app1 = builder1.Build();
        Action mapWithoutOptions = () => app1.MapGrpcValidatedUpload();
        mapWithoutOptions.Should().ThrowExactly<InvalidOperationException>().WithMessage("*AddGrpcUploadService*");

        // Missing pipeline / target
        var builder2 = WebApplication.CreateBuilder();
        builder2.Services.AddFileTransfer(ft => ft.AddGrpcUploadService(o =>
        {
            o.PipelineName = "missing-pipeline";
            o.TargetName = "missing-target";
            o.AuthorizationPolicy = "uploads";
        }));
        using var app2 = builder2.Build();
        Action mapMissingPipeline = () => app2.MapGrpcValidatedUpload();
        mapMissingPipeline.Should().ThrowExactly<InvalidOperationException>().WithMessage("*missing-pipeline*");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private async Task<GrpcTestHost> CreateHostAsync(
        ScanVerdict verdict = ScanVerdict.Clean,
        string detectedMime = "text/plain",
        UploadLimits? limits = null,
        CancellationToken ct = default)
    {
        var caseRoot = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        var stagingDir = Path.Combine(caseRoot, "staging");
        var storageDir = Path.Combine(caseRoot, "storage");
        Directory.CreateDirectory(storageDir);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(kestrel =>
            kestrel.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http2));
        builder.Services
            .AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
        builder.Services
            .AddAuthorizationBuilder()
            .AddPolicy("uploads", policy => policy.RequireAuthenticatedUser());

        builder.Services.AddFileTransfer(ft => ft
            .AddGrpcUploadService(o =>
            {
                o.TargetName = "local";
                o.AuthorizationPolicy = "uploads";
                o.Limits = limits;
            })
            .AddDefaultPipeline(p => p
                .UseStaging(new UploadStagingOptions { Directory = stagingDir })
                .AllowMimeTypes("text/plain")
                .UseMimeDetector(_ => new StubMimeDetector(detectedMime))
                .UseScanner(_ => new StubScanner(verdict, 1024 * 1024)))
            .AddTarget("local", _ => new DirectoryUploadStorage(storageDir)));

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGrpcValidatedUpload();
        await app.StartAsync(ct);

        var address = app.Services
            .GetRequiredService<IServer>()
            .Features
            .Get<IServerAddressesFeature>()!
            .Addresses
            .Single();
        var channel = GrpcChannel.ForAddress(address);
        return new GrpcTestHost(app, channel, storageDir);
    }

    private static Metadata CreateAuthMetadata(string user) => new()
    {
        { TestAuthHandler.UserHeader, user },
    };

    private static GrpcUploadFrame MapCustomFrame(CustomFrame frame)
    {
        if (frame.Field is { } field)
        {
            return GrpcUploadFrame.FormField(field.Name, field.Value);
        }

        if (frame.FileName is { } name)
        {
            return GrpcUploadFrame.StartFile("doc", name, frame.DeclaredLength);
        }

        return GrpcUploadFrame.Chunk(frame.Chunk);
    }

    private sealed record CustomFrame(
        string? FileName = null,
        long? DeclaredLength = null,
        byte[]? Chunk = null,
        UploadField? Field = null);

    private sealed class InMemoryStreamReader<T>(IEnumerable<T> items) : IAsyncStreamReader<T>
    {
        private readonly IEnumerator<T> _enumerator = items.GetEnumerator();

        public T Current => _enumerator.Current;

        public Task<bool> MoveNext(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_enumerator.MoveNext());
        }
    }

    private sealed class GrpcTestHost(
        WebApplication app,
        GrpcChannel channel,
        string storageDir) : IAsyncDisposable
    {
        public GrpcChannel Channel { get; } = channel;

        public string StorageDir { get; } = storageDir;

        public async ValueTask DisposeAsync()
        {
            Channel.Dispose();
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
        public const string UserHeader = "x-test-user";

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
