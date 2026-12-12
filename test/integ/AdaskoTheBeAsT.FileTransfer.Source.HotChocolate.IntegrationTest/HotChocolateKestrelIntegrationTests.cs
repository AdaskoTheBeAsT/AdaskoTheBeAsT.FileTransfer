using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using AdaskoTheBeAsT.FileTransfer.Source.HotChocolate;
using HotChocolate;
using HotChocolate.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Path = System.IO.Path;

namespace AdaskoTheBeAsT.FileTransfer.Source.HotChocolate.IntegrationTest;

public sealed class HotChocolateKestrelIntegrationTests
{
    private static readonly byte[] ValidPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [Fact]
    public async Task SinglePngUploadMutationOverKestrelMultipartCommitsVerifiedFile()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await GraphQlKestrelHost.StartAsync(["image/png"], UploadLimits.Buffered, token);
        using var client = new HttpClient { BaseAddress = host.BaseAddress };

        const string operations = """
                                  {
                                    "query": "mutation ($file: Upload!) { uploadSingle(file: $file) { storageId mimeType length } }",
                                    "variables": { "file": null }
                                  }
                                  """;
        const string map = """{ "0": ["variables.file"] }""";

        using var form = CreateMultipartRequest(operations, map, [("0", "pixel.png", "image/png", ValidPng)]);
        using var response = await client.SendAsync(form, token);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        json.RootElement.TryGetProperty("errors", out _).Should().BeFalse();

        var item = json.RootElement.GetProperty("data").GetProperty("uploadSingle");
        var storageId = item.GetProperty("storageId").GetString()!;
        item.GetProperty("mimeType").GetString().Should().Be("image/png");
        item.GetProperty("length").GetInt64().Should().Be(ValidPng.Length);

        var committedPath = Path.Combine(host.StorageDirectory, storageId);
        File.Exists(committedPath).Should().BeTrue();
        (await File.ReadAllBytesAsync(committedPath, token)).Should().Equal(ValidPng);
    }

    [Fact]
    public async Task MultiFileBatchUploadMutationCommitsAllValidFiles()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await GraphQlKestrelHost.StartAsync(
            ["image/png", "text/plain"],
            UploadLimits.Buffered,
            token);
        using var client = new HttpClient { BaseAddress = host.BaseAddress };

        var textBytes = "Hello from HotChocolate multipart integration test!\n"u8.ToArray();
        const string operations = """
                                  {
                                    "query": "mutation ($files: [Upload!]!) { uploadBatch(files: $files) { storageId mimeType length } }",
                                    "variables": { "files": [null, null] }
                                  }
                                  """;
        const string map = """{ "0": ["variables.files.0"], "1": ["variables.files.1"] }""";

        using var form = CreateMultipartRequest(
            operations,
            map,
            [
                ("0", "pixel.png", "image/png", ValidPng),
                ("1", "notes.txt", "text/plain", textBytes),
            ]);
        using var response = await client.SendAsync(form, token);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        json.RootElement.TryGetProperty("errors", out _).Should().BeFalse();

        var items = json.RootElement.GetProperty("data").GetProperty("uploadBatch").EnumerateArray().ToList();
        items.Should().HaveCount(2);
        items[0].GetProperty("mimeType").GetString().Should().Be("image/png");
        items[1].GetProperty("mimeType").GetString().Should().Be("text/plain");

        var firstPath = Path.Combine(host.StorageDirectory, items[0].GetProperty("storageId").GetString()!);
        var secondPath = Path.Combine(host.StorageDirectory, items[1].GetProperty("storageId").GetString()!);
        (await File.ReadAllBytesAsync(firstPath, token)).Should().Equal(ValidPng);
        (await File.ReadAllBytesAsync(secondPath, token)).Should().Equal(textBytes);
    }

    [Fact]
    public async Task SpoofedPngReturnsStructuredGraphQlErrorAndWritesNothing()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await GraphQlKestrelHost.StartAsync(["image/png"], UploadLimits.Buffered, token);
        using var client = new HttpClient { BaseAddress = host.BaseAddress };

        var fakePng = "<!DOCTYPE html><html><body>not a png</body></html>"u8.ToArray();
        const string operations = """
                                  {
                                    "query": "mutation ($file: Upload!) { uploadSingle(file: $file) { storageId mimeType length } }",
                                    "variables": { "file": null }
                                  }
                                  """;
        const string map = """{ "0": ["variables.file"] }""";

        using var form = CreateMultipartRequest(operations, map, [("0", "evil.png", "image/png", fakePng)]);
        using var response = await client.SendAsync(form, token);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var error = json.RootElement.GetProperty("errors")[0];
        var extensions = error.GetProperty("extensions");
        extensions.GetProperty("code").GetString().Should().Be("FILE_TRANSFER_MIME_NOT_ALLOWED");
        extensions.GetProperty(HotChocolateUploadErrorMapper.UploadErrorExtensionKey).GetString()
            .Should().Be(nameof(UploadError.MimeNotAllowed));

        Directory.GetFiles(host.StorageDirectory).Should().BeEmpty();
    }

    [Fact]
    public async Task OversizedFileReturnsTooLargeGraphQlErrorAndWritesNothing()
    {
        var token = TestContext.Current.CancellationToken;
        var tightLimits = new UploadLimits
        {
            MaxFileBytes = 32,
            MaxBatchBytes = 64
        };
        await using var host = await GraphQlKestrelHost.StartAsync(["image/png"], tightLimits, token);
        using var client = new HttpClient { BaseAddress = host.BaseAddress };

        const string operations = """
                                  {
                                    "query": "mutation ($file: Upload!) { uploadSingle(file: $file) { storageId mimeType length } }",
                                    "variables": { "file": null }
                                  }
                                  """;
        const string map = """{ "0": ["variables.file"] }""";

        using var form = CreateMultipartRequest(operations, map, [("0", "too-big.png", "image/png", ValidPng)]);
        using var response = await client.SendAsync(form, token);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var error = json.RootElement.GetProperty("errors")[0];
        error.GetProperty("extensions").GetProperty("code").GetString().Should().Be("FILE_TRANSFER_TOO_LARGE");

        Directory.GetFiles(host.StorageDirectory).Should().BeEmpty();
    }

    private static HttpRequestMessage CreateMultipartRequest(
        string operationsJson,
        string mapJson,
        (string Key, string FileName, string ContentType, byte[] Content)[] files)
    {
        var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent(operationsJson, Encoding.UTF8, "application/json"), "operations");
        multipart.Add(new StringContent(mapJson, Encoding.UTF8, "application/json"), "map");
        foreach (var (key, fileName, contentType, bytes) in files)
        {
            var fileContent = new ByteArrayContent(bytes);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            multipart.Add(fileContent, key, fileName);
        }

        var request = new HttpRequestMessage(HttpMethod.Post, "/graphql") { Content = multipart };
        request.Headers.Add("GraphQL-Preflight", "1");
        return request;
    }

    public sealed record UploadedFileDto(
        string StorageId,
        string MimeType,
        long Length);

    public sealed class Query
    {
        public string Ping() => "pong";
    }

    public sealed class UploadMutation
    {
        public async Task<UploadedFileDto> UploadSingleAsync(
            IFile file,
            [Service] IHotChocolateUploadExecutor executor,
            CancellationToken cancellationToken)
        {
            var batch = await executor.ExecuteAsync(file, cancellationToken: cancellationToken);
            var stored = batch.Files[0];
            return new UploadedFileDto(stored.Storage.Id, stored.File.MimeType, stored.File.Length);
        }

        public async Task<IReadOnlyList<UploadedFileDto>> UploadBatchAsync(
            IReadOnlyList<IFile> files,
            [Service] IHotChocolateUploadExecutor executor,
            CancellationToken cancellationToken)
        {
            var batch = await executor.ExecuteAsync(files, cancellationToken: cancellationToken);
            return batch.Files
                .Select(s => new UploadedFileDto(s.Storage.Id, s.File.MimeType, s.File.Length))
                .ToList();
        }
    }

    private sealed class GraphQlKestrelHost : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly string _rootDir;
        public string StorageDirectory { get; }
        public Uri BaseAddress { get; }

        private GraphQlKestrelHost(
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

        public static async Task<GraphQlKestrelHost> StartAsync(
            string[] allowedMimeTypes,
            UploadLimits limits,
            CancellationToken token)
        {
            var root = Path.Combine(Path.GetTempPath(), $"hc-kestrel-{Guid.NewGuid():N}");
            var stagingDir = Path.Combine(root, "staging");
            var storageDir = Path.Combine(root, "storage");
            Directory.CreateDirectory(stagingDir);
            Directory.CreateDirectory(storageDir);

            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(k => k.Listen(
                IPAddress.Loopback,
                0,
                o => o.Protocols = HttpProtocols.Http1));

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
                .AddHotChocolateUploads(options =>
                {
                    options.PipelineName = "default";
                    options.TargetName = "disk";
                    options.Limits = limits;
                }));

            builder.Services
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .AddMutationType<UploadMutation>()
                .AddFileTransferUploads();

            var app = builder.Build();
            app.MapGraphQL("/graphql");

            await app.StartAsync(token);
            var address = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            return new GraphQlKestrelHost(app, root, storageDir, new Uri(address));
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
}
