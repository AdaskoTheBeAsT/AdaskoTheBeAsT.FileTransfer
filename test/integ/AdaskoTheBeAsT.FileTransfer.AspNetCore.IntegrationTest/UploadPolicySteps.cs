using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using AdaskoTheBeAsT.FileTransfer.Source.Multipart;
using Alba;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Reqnroll;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore.IntegrationTest;

[Binding]
public sealed class UploadPolicySteps
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "uploads-policy-" + Guid.NewGuid().ToString("N"));
    private readonly ScenarioScanner _scanner = new();
    private IAlbaHost? _host;
    private IScenarioResult _result = null!;
    private byte[] _payload = [];
    private string _claimedMime = "";

    private string Staging => Path.Combine(_root, "staging");
    private string Destination => Path.Combine(_root, "final");

    [BeforeScenario]
    public async Task StartHost() =>
        _host = await AlbaHost.For(
            Host.CreateDefaultBuilder().ConfigureLogging(logging => logging.ClearProviders())
                .ConfigureWebHostDefaults(web => web
                    .ConfigureServices(services =>
                    {
                        const string scheme = UploadTestAuthentication.SchemeName;
                        services.AddAuthentication(scheme)
                            .AddScheme<AuthenticationSchemeOptions, UploadTestAuthentication>(scheme, null);
                        services.AddAuthorizationBuilder().AddPolicy(
                            "upload",
                            policy => policy.RequireClaim(ClaimTypes.NameIdentifier, "owner"));
                        services.AddFileTransfer(ft => ft
                            .AddAspNetCoreEndpoints()
                            .AddBufferedFormSource("buffered")
                            .AddStreamingMultipartSource("streaming")
                            .AddDefaultPipeline(p => p
                                .UseStaging(new UploadStagingOptions { Directory = Staging })
                                .AllowMimeTypes("text/plain")
                                .UseLibmagicMimeDetector()
                                .UseScanner(_ => _scanner))
                            .AddDirectoryTarget("disk", Destination));
                    })
                    .Configure(app =>
                    {
                        app.UseRouting();
                        app.UseAuthentication();
                        app.UseAuthorization();
                        app.UseEndpoints(endpoints =>
                        {
                            endpoints.MapValidatedUpload(
                                "/buffered",
                                new UploadEndpointOptions
                                {
                                    SourceName = "buffered",
                                    TargetName = "disk",
                                    AuthorizationPolicy = "upload",
                                });
                            endpoints.MapValidatedUpload(
                                "/streaming",
                                new UploadEndpointOptions
                                {
                                    SourceName = "streaming",
                                    TargetName = "disk",
                                    AuthorizationPolicy = "upload",
                                });
                        });
                    })));

    [AfterScenario]
    public async Task StopHost()
    {
        try
        {
            if (_host is not null)
            {
                await _host.DisposeAsync();
            }
        }
        finally
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
    }

    [Given("the scanner returns {word}")]
    public void ScannerReturns(string verdict) => _scanner.Verdict = Enum.Parse<ScanVerdict>(verdict);

    [Given("a plain text file declared as PDF")]
    public void TextDeclaredAsPdf()
    {
        _payload = "This document is plain text.\n"u8.ToArray();
        _claimedMime = "application/pdf";
    }

    [Given("a PDF file declared as plain text")]
    public void PdfDeclaredAsText()
    {
        _payload = "%PDF-1.7\n% Test fixture\n"u8.ToArray();
        _claimedMime = "text/plain";
    }

    [When("the owner posts the file to the {word} endpoint")]
    public Task PostAsOwner(string mode) => PostAs("owner", mode);

    [When("{word} posts the file to the {word} endpoint")]
    public async Task PostAs(
        string caller,
        string mode)
    {
        using var form = new MultipartFormDataContent("uploads-policy-boundary");
        var file = new ByteArrayContent(_payload);
        file.Headers.ContentType = new MediaTypeHeaderValue(_claimedMime);
        form.Add(file, "files", "upload.bin");
        var body = await form.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        var contentType = form.Headers.ContentType!.ToString();
        _result = await _host!.Scenario(scenario =>
        {
            scenario.Post.Url($"/{mode}");
            scenario.ByteArray(body);
            scenario.WithRequestHeader("Content-Type", contentType);
            scenario.WithRequestHeader("X-Upload-Id", Guid.NewGuid().ToString("D"));
            if (caller != "anonymous")
            {
                scenario.WithRequestHeader(UploadTestAuthentication.UserHeader, caller);
            }

            scenario.ConfigureHttpContext(context =>
            {
                context.Request.ContentLength = body.Length;
                // TestServer has no Kestrel request-body-size feature. The wire tests verify enforcement.
                context.Features.Set<IHttpMaxRequestBodySizeFeature>(new WritableBodyLimit());
            });
            scenario.IgnoreStatusCode();
        });
    }

    [Then("the HTTP response is {int}")]
    public void AssertStatus(int status) => _result.Context.Response.StatusCode.Should().Be(status);

    [Then("the error code is {word}")]
    public async Task AssertError(string error)
    {
        using var body = JsonDocument.Parse(await _result.ReadAsBytesAsync());
        body.RootElement.GetProperty("error").GetString().Should().Be(error);
    }

    [Then("the scanner and storage receive the original plain text bytes")]
    public async Task AssertStoredBytes()
    {
        _scanner.Inputs.Should().ContainSingle().Which.Should().Equal(_payload);
        var result = await _result.ReadAsJsonAsync<UploadBatchResult>();
        var stored = result!.Files.Should().ContainSingle().Which;
        stored.File.MimeType.Should().Be("text/plain");
        stored.File.Length.Should().Be(_payload.Length);
        var path = Directory.EnumerateFiles(Destination).Should().ContainSingle().Which;
        Path.GetFileName(path).Should().Be(stored.Storage.Id);
        (await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken)).Should().Equal(_payload);
    }

    [Then("the scanner was not called")]
    public void AssertNoScan() => _scanner.Inputs.Should().BeEmpty();

    [Then("the scanner was called once")]
    public void AssertOneScan() => _scanner.Inputs.Should().ContainSingle();

    [Then("nothing was stored")]
    public void AssertNothingStored() => Directory.Exists(Destination).Should().BeFalse();

    [Then("there are no staged files left")]
    public void AssertNoStaging()
    {
        if (Directory.Exists(Staging))
        {
            Directory.EnumerateFileSystemEntries(Staging).Should().BeEmpty();
        }
    }

    private sealed class ScenarioScanner : IUploadScanner
    {
        public long MaximumFileBytes => 1024 * 1024;
        public ScanVerdict Verdict { get; set; } = ScanVerdict.Clean;
        public List<byte[]> Inputs { get; } = [];

        public async Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken)
        {
            using var copy = new MemoryStream();
            await source.CopyToAsync(copy, cancellationToken);
            copy.Length.Should().Be(length);
            Inputs.Add(copy.ToArray());
            return Verdict;
        }
    }

    private sealed class WritableBodyLimit : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly => false;
        public long? MaxRequestBodySize { get; set; }
    }
}
