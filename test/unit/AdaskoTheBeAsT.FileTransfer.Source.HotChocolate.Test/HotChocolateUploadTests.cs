using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using HotChocolate;
using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Path = System.IO.Path;

namespace AdaskoTheBeAsT.FileTransfer.Source.HotChocolate.Test;

public sealed class HotChocolateUploadTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ft-hc-test-{Guid.NewGuid():N}");

    [Fact]
    public async Task SingleFileMutationExecutesThroughPipelineAndStoresFile()
    {
        var ct = TestContext.Current.CancellationToken;
        var (provider, storageDir) = CreateGraphQLServiceProvider();
        await using var providerScope = provider;

        var executor = await provider.GetRequestExecutorAsync(cancellationToken: ct);
        var payload = Encoding.UTF8.GetBytes("hello from hotchocolate");
        var file = new StreamFile("note.txt", () => new MemoryStream(payload, writable: false), payload.Length);

        var request = OperationRequestBuilder.New()
            .SetDocument(
                "mutation ($file: Upload!, $tag: String!) { uploadSingle(file: $file, tag: $tag) { storageId fileName mimeType length tag } }")
            .SetVariableValues(
                new Dictionary<string, object?>
                {
                    ["file"] = "f0",
                    ["tag"] = "invoice",
                })
            .AddFile("f0", file)
            .Build();

        await using var result = await executor.ExecuteAsync(request, ct);
        var json = result.ToJson();
        using var doc = JsonDocument.Parse(json);
        doc.RootElement.TryGetProperty("errors", out _).Should().BeFalse(json);

        var uploaded = doc.RootElement.GetProperty("data").GetProperty("uploadSingle");
        var storageId = uploaded.GetProperty("storageId").GetString()!;
        uploaded.GetProperty("fileName").GetString().Should().Be("note.txt");
        uploaded.GetProperty("mimeType").GetString().Should().Be("text/plain");
        uploaded.GetProperty("length").GetInt64().Should().Be(payload.Length);
        uploaded.GetProperty("tag").GetString().Should().Be("invoice");

        (await File.ReadAllBytesAsync(Path.Combine(storageDir, storageId), ct)).Should().Equal(payload);
    }

    [Fact]
    public async Task MultiFileMutationStreamsAllFilesAndReportsProgress()
    {
        var ct = TestContext.Current.CancellationToken;
        var progress = new RecordingUploadProgress();
        var (provider, storageDir) = CreateGraphQLServiceProvider(progress: progress);
        await using var providerScope = provider;

        var executor = await provider.GetRequestExecutorAsync(cancellationToken: ct);
        var payload1 = Encoding.UTF8.GetBytes("first graphql file");
        var payload2 = Encoding.UTF8.GetBytes("second graphql file");
        var file1 = new StreamFile("first.txt", () => new MemoryStream(payload1, writable: false), payload1.Length);
        var file2 = new StreamFile("second.txt", () => new MemoryStream(payload2, writable: false), payload2.Length);

        var request = OperationRequestBuilder.New()
            .SetDocument("mutation ($files: [Upload!]!) { uploadMany(files: $files) { storageId fileName length } }")
            .SetVariableValues(new Dictionary<string, object?> { ["files"] = new[] { "f0", "f1" } })
            .AddFile("f0", file1)
            .AddFile("f1", file2)
            .Build();

        await using var result = await executor.ExecuteAsync(request, ct);
        using var doc = JsonDocument.Parse(result.ToJson());
        doc.RootElement.TryGetProperty("errors", out _).Should().BeFalse();

        var items = doc.RootElement.GetProperty("data").GetProperty("uploadMany");
        items.GetArrayLength().Should().Be(2);
        items[0].GetProperty("fileName").GetString().Should().Be("first.txt");
        items[1].GetProperty("fileName").GetString().Should().Be("second.txt");

        (await File.ReadAllBytesAsync(Path.Combine(storageDir, items[0].GetProperty("storageId").GetString()!), ct))
            .Should().Equal(payload1);
        (await File.ReadAllBytesAsync(Path.Combine(storageDir, items[1].GetProperty("storageId").GetString()!), ct))
            .Should().Equal(payload2);

        progress.Stages.Should().Contain(UploadStage.Receiving);
        progress.Stages.Should().Contain(UploadStage.CheckingMime);
        progress.Stages.Should().Contain(UploadStage.Scanning);
        progress.Stages.Should().Contain(UploadStage.Storing);
        progress.Stages.Should().Contain(UploadStage.Completed);
    }

    [Theory]
    [InlineData(ScanVerdict.Infected, "text/plain", 1024, "FILE_TRANSFER_MALWARE", nameof(UploadError.Malware))]
    [InlineData(
        ScanVerdict.Unavailable,
        "text/plain",
        1024,
        "FILE_TRANSFER_SCANNER_UNAVAILABLE",
        nameof(UploadError.ScannerUnavailable))]
    [InlineData(
        ScanVerdict.Clean,
        "application/octet-stream",
        1024,
        "FILE_TRANSFER_MIME_NOT_ALLOWED",
        nameof(UploadError.MimeNotAllowed))]
    [InlineData(ScanVerdict.Clean, "text/plain", 4, "FILE_TRANSFER_TOO_LARGE", nameof(UploadError.TooLarge))]
    public async Task ErrorFilterMapsUploadRejectedExceptionsWithoutLeakingInternalMessages(
        ScanVerdict verdict,
        string detectedMime,
        long maxFileBytes,
        string expectedCode,
        string expectedUploadError)
    {
        var ct = TestContext.Current.CancellationToken;
        var (provider, storageDir) = CreateGraphQLServiceProvider(
            verdict: verdict,
            detectedMime: detectedMime,
            limits: new UploadLimits
            {
                MaxFileBytes = maxFileBytes,
                MaxBatchBytes = Math.Max(maxFileBytes, 1024)
            });
        await using var providerScope = provider;

        var executor = await provider.GetRequestExecutorAsync(cancellationToken: ct);
        var payload = Encoding.UTF8.GetBytes("0123456789");
        var file = new StreamFile("bad.txt", () => new MemoryStream(payload, writable: false), payload.Length);

        var request = OperationRequestBuilder.New()
            .SetDocument("mutation ($file: Upload!) { uploadSingle(file: $file, tag: \"t\") { storageId } }")
            .SetVariableValues(new Dictionary<string, object?> { ["file"] = "f0" })
            .AddFile("f0", file)
            .Build();

        await using var result = await executor.ExecuteAsync(request, ct);
        using var doc = JsonDocument.Parse(result.ToJson());
        var error = doc.RootElement.GetProperty("errors")[0];
        error.GetProperty("message").GetString().Should().Be(expectedUploadError);
        var extensions = error.GetProperty("extensions");
        extensions.GetProperty("code").GetString().Should().Be(expectedCode);
        extensions.GetProperty(HotChocolateUploadErrorMapper.UploadErrorExtensionKey).GetString().Should()
            .Be(expectedUploadError);
        Directory.EnumerateFiles(storageDir).Should().BeEmpty();
    }

    [Fact]
    public void ErrorMapperMapsEveryUploadErrorToDistinctCodeAndGraphQLException()
    {
        var allErrors = Enum.GetValues<UploadError>();
        var codes = new HashSet<string>(StringComparer.Ordinal);

        foreach (var uploadError in allErrors)
        {
            var code = HotChocolateUploadErrorMapper.ToErrorCode(uploadError);
            code.Should().StartWith("FILE_TRANSFER_");
            codes.Add(code).Should().BeTrue();

            var rejected = new UploadRejectedException(uploadError, "secret internal detail");
            var gqlError = HotChocolateUploadErrorMapper.ToError(rejected);
            gqlError.Message.Should().Be(uploadError.ToString());
            gqlError.Code.Should().Be(code);
            gqlError.Extensions![HotChocolateUploadErrorMapper.UploadErrorExtensionKey].Should()
                .Be(uploadError.ToString());

            var gqlException = HotChocolateUploadErrorMapper.ToGraphQLException(rejected);
            gqlException.Errors.Should().ContainSingle().Which.Code.Should().Be(code);
        }
    }

    [Fact]
    public async Task HttpMultipartGraphQLRequestSpecWorksEndToEndOverTestServer()
    {
        var ct = TestContext.Current.CancellationToken;
        var caseRoot = Path.Combine(_root, "http-e2e");
        var stagingDir = Path.Combine(caseRoot, "staging");
        var storageDir = Path.Combine(caseRoot, "storage");
        Directory.CreateDirectory(storageDir);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddFileTransfer(ft => ft
            .AddHotChocolateUploads(o => o.TargetName = "local")
            .AddDefaultPipeline(p => p
                .UseStaging(new UploadStagingOptions { Directory = stagingDir })
                .AllowMimeTypes("text/plain")
                .UseMimeDetector(_ => new StubMimeDetector("text/plain"))
                .UseScanner(_ => new StubScanner(ScanVerdict.Clean, 1024 * 1024)))
            .AddTarget("local", _ => new DirectoryUploadStorage(storageDir)));

        builder.Services
            .AddGraphQLServer()
            .AddFileTransferUploads()
            .AddQueryType<Query>()
            .AddMutationType<Mutation>();

        await using var app = builder.Build();
        app.MapGraphQL("/graphql");
        await app.StartAsync(ct);

        using var client = app.GetTestClient();
        var payload = Encoding.UTF8.GetBytes("graphql multipart spec body");

        using var form = new MultipartFormDataContent();
        form.Add(
            new StringContent(
                """{"query":"mutation($file: Upload!) { uploadSingle(file: $file, tag: \"http\") { storageId fileName mimeType length tag } }","variables":{"file":null}}""",
                Encoding.UTF8,
                "application/json"),
            "operations");
        form.Add(
            new StringContent("""{"0":["variables.file"]}""", Encoding.UTF8, "application/json"),
            "map");
        var fileContent = new ByteArrayContent(payload);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(fileContent, "0", "spec.txt");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/graphql") { Content = form };
        request.Headers.Add("GraphQL-Preflight", "1");

        using var response = await client.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);

        using var doc = JsonDocument.Parse(body);
        doc.RootElement.TryGetProperty("errors", out _).Should().BeFalse(body);
        var uploaded = doc.RootElement.GetProperty("data").GetProperty("uploadSingle");
        var storageId = uploaded.GetProperty("storageId").GetString()!;
        uploaded.GetProperty("fileName").GetString().Should().Be("spec.txt");
        uploaded.GetProperty("length").GetInt64().Should().Be(payload.Length);
        (await File.ReadAllBytesAsync(Path.Combine(storageDir, storageId), ct)).Should().Equal(payload);

        await app.StopAsync(ct);
    }

    [Fact]
    public async Task ExecutorValidatesNullFilesDeclaredLengthMismatchAndFieldLimits()
    {
        var ct = TestContext.Current.CancellationToken;
        var (provider, _) = CreateGraphQLServiceProvider();
        await using var providerScope = provider;
        await using var scope = provider.CreateAsyncScope();
        var executor = scope.ServiceProvider.GetRequiredService<IHotChocolateUploadExecutor>();

        // Null file element -> InvalidUpload
        var nullErr = await FluentActions.Awaiting(() =>
                executor.ExecuteAsync([null!], cancellationToken: ct))
            .Should().ThrowExactlyAsync<UploadRejectedException>();
        nullErr.Which.Error.Should().Be(UploadError.InvalidUpload);

        // Declared length mismatch -> InvalidUpload
        var mismatchFile = new StreamFile("mismatch.txt", () => new MemoryStream([1, 2, 3]), length: 10);
        var mismatchErr = await FluentActions.Awaiting(() =>
                executor.ExecuteAsync(mismatchFile, cancellationToken: ct))
            .Should().ThrowExactlyAsync<UploadRejectedException>();
        mismatchErr.Which.Error.Should().Be(UploadError.InvalidUpload);

        // Too many metadata fields -> InvalidUpload
        var okFile = new StreamFile("ok.txt", () => new MemoryStream([1, 2, 3]), length: 3);
        var tooManyFields = await FluentActions.Awaiting(() =>
                executor.ExecuteAsync(
                    okFile,
                    new HotChocolateUploadExecutionOptions
                    {
                        Limits = new UploadLimits
                        {
                            MaxFields = 1,
                            MaxFileBytes = 1024,
                            MaxBatchBytes = 1024
                        },
                        Fields = [new UploadField("a", "1"), new UploadField("b", "2")],
                    },
                    cancellationToken: ct))
            .Should().ThrowExactlyAsync<UploadRejectedException>();
        tooManyFields.Which.Error.Should().Be(UploadError.InvalidUpload);

        // Oversized field -> TooLarge
        var bigField = await FluentActions.Awaiting(() =>
                executor.ExecuteAsync(
                    okFile,
                    new HotChocolateUploadExecutionOptions
                    {
                        Limits = new UploadLimits
                        {
                            MaxFieldBytes = 4,
                            MaxFileBytes = 1024,
                            MaxBatchBytes = 1024
                        },
                        Fields = [new UploadField("key", "value-exceeding-limit")],
                    },
                    cancellationToken: ct))
            .Should().ThrowExactlyAsync<UploadRejectedException>();
        bigField.Which.Error.Should().Be(UploadError.TooLarge);
    }

    [Fact]
    public async Task AddFileTransferUploadsValidatesConfiguredDefaultsAtSchemaCreation()
    {
        var ct = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft.AddHotChocolateUploads(o =>
        {
            o.PipelineName = "missing-pipeline";
            o.TargetName = "missing-target";
        }));
        services
            .AddGraphQL()
            .AddFileTransferUploads()
            .AddQueryType<Query>()
            .AddMutationType<Mutation>();

        await using var provider = services.BuildServiceProvider();
        Func<Task> buildSchema = async () => _ = await provider.GetRequestExecutorAsync(cancellationToken: ct);
        await buildSchema.Should().ThrowAsync<InvalidOperationException>().WithMessage("*missing-pipeline*");

        // Without default HotChocolateUploadOptions, explicit per-mutation options work with custom pipeline names
        var caseRoot = Path.Combine(_root, "custom-named");
        var stagingDir = Path.Combine(caseRoot, "staging");
        var storageDir = Path.Combine(caseRoot, "storage");
        Directory.CreateDirectory(storageDir);

        var services2 = new ServiceCollection();
        services2.AddFileTransfer(ft => ft
            .AddHotChocolateUploads()
            .AddPipeline(
                "custom-pipe",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = stagingDir })
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector(_ => new StubMimeDetector("text/plain"))
                    .UseScanner(_ => new StubScanner(ScanVerdict.Clean, 1024)))
            .AddTarget("custom-target", _ => new DirectoryUploadStorage(storageDir)));
        services2
            .AddGraphQL()
            .AddFileTransferUploads()
            .AddQueryType<Query>()
            .AddMutationType<Mutation>();

        await using var provider2 = services2.BuildServiceProvider();
        var reqExec = await provider2.GetRequestExecutorAsync(cancellationToken: ct);
        var payload = Encoding.UTF8.GetBytes("custom pipeline upload");
        var request = OperationRequestBuilder.New()
            .SetDocument("mutation ($file: Upload!) { uploadCustom(file: $file) { storageId fileName } }")
            .SetVariableValues(new Dictionary<string, object?> { ["file"] = "f0" })
            .AddFile(
                "f0",
                new StreamFile("custom.txt", () => new MemoryStream(payload, writable: false), payload.Length))
            .Build();
        await using var result = await reqExec.ExecuteAsync(request, ct);
        using var doc = JsonDocument.Parse(result.ToJson());
        doc.RootElement.TryGetProperty("errors", out _).Should().BeFalse();
        doc.RootElement.GetProperty("data").GetProperty("uploadCustom").GetProperty("fileName").GetString().Should()
            .Be("custom.txt");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private (ServiceProvider Provider, string StorageDir) CreateGraphQLServiceProvider(
        ScanVerdict verdict = ScanVerdict.Clean,
        string detectedMime = "text/plain",
        UploadLimits? limits = null,
        IUploadProgress? progress = null)
    {
        var caseRoot = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        var stagingDir = Path.Combine(caseRoot, "staging");
        var storageDir = Path.Combine(caseRoot, "storage");
        Directory.CreateDirectory(storageDir);

        var services = new ServiceCollection();
        if (progress is not null)
        {
            services.AddSingleton(progress);
        }

        services.AddFileTransfer(ft => ft
            .AddHotChocolateUploads(o =>
            {
                o.TargetName = "local";
                o.Limits = limits;
            })
            .AddDefaultPipeline(p => p
                .UseStaging(new UploadStagingOptions { Directory = stagingDir })
                .AllowMimeTypes("text/plain")
                .UseMimeDetector(_ => new StubMimeDetector(detectedMime))
                .UseScanner(_ => new StubScanner(verdict, 1024 * 1024)))
            .AddTarget("local", _ => new DirectoryUploadStorage(storageDir)));

        services
            .AddGraphQL()
            .AddFileTransferUploads()
            .AddQueryType<Query>()
            .AddMutationType<Mutation>();

        return (services.BuildServiceProvider(), storageDir);
    }

    public sealed record UploadedFilePayload(
        string StorageId,
        string FileName,
        string MimeType,
        long Length,
        string? Tag);

    public sealed class Query
    {
        public string Ping() => "pong";
    }

    public sealed class Mutation
    {
        public async Task<UploadedFilePayload> UploadSingleAsync(
            IFile file,
            string tag,
            [Service] IHotChocolateUploadExecutor executor,
            CancellationToken cancellationToken)
        {
            var batch = await executor.ExecuteAsync(
                file,
                new HotChocolateUploadExecutionOptions
                {
                    Fields = [new UploadField("tag", tag)],
                },
                cancellationToken: cancellationToken);
            var stored = batch.Files[0];
            return new UploadedFilePayload(
                stored.Storage.Id,
                stored.File.Original.FileName,
                stored.File.MimeType,
                stored.File.Length,
                batch.Fields[0].Value);
        }

        public async Task<IReadOnlyList<UploadedFilePayload>> UploadManyAsync(
            IReadOnlyList<IFile> files,
            [Service] IHotChocolateUploadExecutor executor,
            [Service] IUploadProgress? progress,
            CancellationToken cancellationToken)
        {
            var batch = await executor.ExecuteAsync(files, progress: progress, cancellationToken: cancellationToken);
            return batch.Files
                .Select(s => new UploadedFilePayload(
                    s.Storage.Id,
                    s.File.Original.FileName,
                    s.File.MimeType,
                    s.File.Length,
                    null))
                .ToArray();
        }

        public async Task<UploadedFilePayload> UploadCustomAsync(
            IFile file,
            [Service] IHotChocolateUploadExecutor executor,
            CancellationToken cancellationToken)
        {
            var batch = await executor.ExecuteAsync(
                file,
                new HotChocolateUploadExecutionOptions
                {
                    PipelineName = "custom-pipe",
                    TargetName = "custom-target",
                },
                cancellationToken: cancellationToken);
            var stored = batch.Files[0];
            return new UploadedFilePayload(
                stored.Storage.Id,
                stored.File.Original.FileName,
                stored.File.MimeType,
                stored.File.Length,
                null);
        }
    }

    private sealed class RecordingUploadProgress : IUploadProgress
    {
        public List<UploadStage> Stages { get; } = [];

        public ValueTask ReportAsync(
            UploadProgress progress,
            CancellationToken cancellationToken)
        {
            Stages.Add(progress.Stage);
            return ValueTask.CompletedTask;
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
