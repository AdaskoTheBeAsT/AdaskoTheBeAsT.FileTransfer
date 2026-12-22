using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AdaskoTheBeAsT.FileTransfer;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using UploadApi.Options;
using UploadApi.Security;

namespace UploadApi.IntegrationTest;

public sealed class UploadApiOwaspSecurityTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "uploadapi-owasp-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task SecurityHeadersAndAntiCachingAreAppliedWithoutServerBanner()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                BaseAddress = new Uri("http://localhost"),
            });

        using var request = new HttpRequestMessage(HttpMethod.Post, "/demo/session");
        request.Headers.Add("X-Upload-Demo", "1");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        response.Headers.Contains("Server").Should().BeFalse();
        response.Headers.Contains("X-Powered-By").Should().BeFalse();
        response.Headers.GetValues("X-Content-Type-Options").Should().Contain("nosniff");
        response.Headers.GetValues("X-Frame-Options").Should().Contain("DENY");
        response.Headers.GetValues("Referrer-Policy").Should().Contain("no-referrer");
        response.Headers.GetValues("Cross-Origin-Resource-Policy").Should().Contain("same-origin");
        response.Headers.TryGetValues("Content-Security-Policy", out var csp).Should().BeTrue();
        string.Join(' ', csp!).Should().Contain("default-src 'none'").And.Contain("frame-ancestors 'none'");
        response.Headers.Contains("Permissions-Policy").Should().BeTrue();

        // Development defaults disable HSTS over HTTP.
        response.Headers.Contains("Strict-Transport-Security").Should().BeFalse();

        // Anti-caching headers on /demo/*
        response.Headers.CacheControl.Should().NotBeNull();
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        response.Headers.GetValues("Pragma").Should().Contain("no-cache");
        response.Content.Headers.TryGetValues("Expires", out var expires).Should().BeTrue();
        expires.Should().Contain("0");
    }

    [Fact]
    public async Task ProductionHttpsSettingsEnableHstsHostPrefixCookieAndStrictHostFiltering()
    {
        using var factory = CreateFactory(
            environment: "Production",
            extraConfig: new Dictionary<string, string?>
            {
                ["AllowedHosts"] = "uploads.internal.example.com",
                ["Https:EnableHsts"] = "true",
                ["Https:EnableHttpsRedirection"] = "true",
            });

        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                BaseAddress = new Uri("https://uploads.internal.example.com"),
            });

        // Trusted Host over HTTPS receives HSTS + __Host- Secure HttpOnly Strict cookie.
        using (var okReq = new HttpRequestMessage(HttpMethod.Post, "/demo/session"))
        {
            okReq.Headers.Add("X-Upload-Demo", "1");
            using var okRes = await client.SendAsync(okReq, TestContext.Current.CancellationToken);
            okRes.StatusCode.Should().Be(HttpStatusCode.NoContent);
            okRes.Headers.TryGetValues("Strict-Transport-Security", out var hsts).Should().BeTrue();
            string.Join(' ', hsts!).Should().Contain("max-age=").And.Contain("includeSubDomains");

            okRes.Headers.TryGetValues("Set-Cookie", out var setCookies).Should().BeTrue();
            var cookieHeader = string.Join("; ", setCookies!);
            cookieHeader.Should().Contain("__Host-Adasko.UploadDemo=");
            cookieHeader.Should().ContainEquivalentOf("httponly");
            cookieHeader.Should().ContainEquivalentOf("samesite=strict");
            cookieHeader.Should().ContainEquivalentOf("secure");
        }

        // Untrusted Host header is rejected with 400 by HostFilteringMiddleware.
        using (var badHostReq = new HttpRequestMessage(HttpMethod.Get, "/health/live"))
        {
            badHostReq.Headers.Host = "evil.attacker.example";
            using var badHostRes = await client.SendAsync(badHostReq, TestContext.Current.CancellationToken);
            badHostRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
    }

    [Fact]
    public async Task CorrelationIdEchoesValidValuesAndReplacesMaliciousInput()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("http://localhost"),
            });

        using (var validReq = new HttpRequestMessage(HttpMethod.Get, "/health/live"))
        {
            validReq.Headers.Add("X-Correlation-ID", "req_2026-12-01.abc");
            using var validRes = await client.SendAsync(validReq, TestContext.Current.CancellationToken);
            validRes.StatusCode.Should().Be(HttpStatusCode.OK);
            validRes.Headers.GetValues("X-Correlation-ID").Should().ContainSingle("req_2026-12-01.abc");
        }

        // Spaces / disallowed characters / excessive length must be replaced with a safe GUID.
        var oversized = new string('a', 100);
        using (var badReq = new HttpRequestMessage(HttpMethod.Get, "/health/live"))
        {
            badReq.Headers.Add("X-Correlation-ID", oversized);
            using var badRes = await client.SendAsync(badReq, TestContext.Current.CancellationToken);
            badRes.StatusCode.Should().Be(HttpStatusCode.OK);
            var echoed = badRes.Headers.GetValues("X-Correlation-ID").Single();
            echoed.Should().NotBe(oversized);
            echoed.Length.Should().BeLessThanOrEqualTo(64);
            echoed.Should().MatchRegex("^[A-Za-z0-9._-]{1,64}$");
        }
    }

    [Fact]
    public async Task SessionRateLimiterReturns429ProblemDetailsWithRetryAfterAndCorrelationId()
    {
        using var factory = CreateFactory(
            extraConfig: new Dictionary<string, string?>
            {
                ["RateLimiter:Enabled"] = "true",
                ["RateLimiter:Session:PermitLimit"] = "2",
                ["RateLimiter:Session:WindowSeconds"] = "60",
                ["RateLimiter:Session:QueueLimit"] = "0",
            });

        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("http://localhost"),
            });

        for (var i = 0; i < 2; i++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/demo/session");
            req.Headers.Add("X-Upload-Demo", "1");
            using var res = await client.SendAsync(req, TestContext.Current.CancellationToken);
            res.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        using var limitedReq = new HttpRequestMessage(HttpMethod.Post, "/demo/session");
        limitedReq.Headers.Add("X-Upload-Demo", "1");
        limitedReq.Headers.Add("X-Correlation-ID", "rate-limit-check-1");
        using var limitedRes = await client.SendAsync(limitedReq, TestContext.Current.CancellationToken);

        limitedRes.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        limitedRes.Headers.Contains("Retry-After").Should().BeTrue();
        var body = await limitedRes.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("status").GetInt32().Should().Be(429);
        doc.RootElement.GetProperty("correlationId").GetString().Should().Be("rate-limit-check-1");
    }

    [Fact]
    public async Task DemoSessionRejectsMissingHeaderAndUnexpectedBody()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("http://localhost"),
            });

        using (var noHeader = await client.PostAsync(
                   "/demo/session",
                   content: null,
                   TestContext.Current.CancellationToken))
        {
            noHeader.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        using var withBodyReq = new HttpRequestMessage(HttpMethod.Post, "/demo/session")
        {
            Content = new StringContent("{\"unexpected\":true}", Encoding.UTF8, "application/json"),
        };
        withBodyReq.Headers.Add("X-Upload-Demo", "1");
        using var withBodyRes = await client.SendAsync(withBodyReq, TestContext.Current.CancellationToken);
        withBodyRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public void CorsStartupValidationRejectsWildcardOrigin()
    {
        var act = () =>
        {
            using var factory = CreateFactory(
                extraConfig: new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Cors:Enabled"] = "true",
                    ["Cors:AllowedOrigins:0"] = "*",
                });
            using var client = factory.CreateClient();
        };

        act.Should().Throw<Microsoft.Extensions.Options.OptionsValidationException>().WithMessage("*wildcard*");
    }

    [Fact]
    public void ForwardedHeadersStartupValidationRejectsInvalidCidr()
    {
        var act = () =>
        {
            using var factory = CreateFactory(
                extraConfig: new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["ForwardedHeaders:Enabled"] = "true",
                    ["ForwardedHeaders:KnownNetworks:0"] = "not-a-valid-cidr",
                });
            using var client = factory.CreateClient();
        };

        act.Should().Throw<Microsoft.Extensions.Options.OptionsValidationException>().WithMessage("*ForwardedHeaders*");
    }

    [Fact]
    public void StartupValidationPreservesOptionsValidationExceptionWhenHostDisposesBeforeStart()
    {
        var hostDisposed = new HostDisposalSignal();

        var act = () =>
        {
            using var factory = CreateFactory(
                extraConfig: new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["ForwardedHeaders:Enabled"] = "true",
                    ["ForwardedHeaders:KnownNetworks:0"] = "not-a-valid-cidr",
                },
                configureServices: services =>
                {
                    services.AddSingleton(_ => new HostDisposalTracker(hostDisposed));
                    services.AddOptions<ForwardedHeadersSettings>()
                        .Validate<HostDisposalTracker>(static (
                            _,
                            _) => true);
                },
                beforeHostStart: () => hostDisposed.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue());
            using var client = factory.CreateClient();
        };

        act.Should().Throw<Microsoft.Extensions.Options.OptionsValidationException>().WithMessage("*ForwardedHeaders*");
    }

    [Fact]
    public async Task UnhandledExceptionReturnsSanitizedRfc9457ProblemDetailsWithoutInternalDisclosure()
    {
        using var factory = new UploadApiWebApplicationFactory(builder =>
        {
            Directory.CreateDirectory(_tempRoot);
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((
                _,
                config) =>
            {
                config.AddInMemoryCollection(
                    new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Uploads:DataRoot"] = _tempRoot,
                        ["AllowedHosts"] = "localhost",
                        ["Https:EnableHsts"] = "false",
                        ["Https:EnableHttpsRedirection"] = "false",
                    });
            });
            builder.ConfigureServices(services =>
            {
                services.AddFileTransfer(ft => ft
                    .ReplacePipeline(
                        "demo",
                        p => p
                            .UseStaging("shared")
                            .AllowMimeTypes("text/plain")
                            .UseLibmagicMimeDetector()
                            .UseScanner(_ => new FakeCleanScanner()))
                    .ReplaceTarget("disk", _ => new ThrowingUploadStorage()));
            });
        });

        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("http://localhost"),
                HandleCookies = true,
            });

        using (var sessionReq = new HttpRequestMessage(HttpMethod.Post, "/demo/session"))
        {
            sessionReq.Headers.Add("X-Upload-Demo", "1");
            using var sessionRes = await client.SendAsync(sessionReq, TestContext.Current.CancellationToken);
            sessionRes.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(Encoding.UTF8.GetBytes("hello world"));
        fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse("text/plain");
        form.Add(fileContent, "files", "note.txt");

        using var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/uploads/stream") { Content = form };
        uploadReq.Headers.Add("X-Upload-Id", Guid.NewGuid().ToString("D"));
        uploadReq.Headers.Add("X-Correlation-ID", "err-check-500");

        using var response = await client.SendAsync(uploadReq, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.Should().NotContain("SUPER_SECRET_INTERNAL_PATH");
        body.Should().NotContain("ThrowingUploadStorage");
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("status").GetInt32().Should().Be(500);
        doc.RootElement.GetProperty("correlationId").GetString().Should().Be("err-check-500");
        doc.RootElement.TryGetProperty("traceId", out _).Should().BeTrue();
    }

    [Fact]
    public void LogEntrySanitizerStripsControlAndBidiCharsAndRedactsSensitiveHeaders()
    {
        LogEntrySanitizer.Sanitize("ok\r\nforged\u202Eline\t1").Should().Be("okforgedline1");
        LogEntrySanitizer.RedactHeaderValue("Authorization", "Bearer secret-token").Should().Be("[REDACTED]");
        LogEntrySanitizer.RedactHeaderValue("Cookie", "__Host-Adasko.UploadDemo=abc").Should().Be("[REDACTED]");
        LogEntrySanitizer.RedactHeaderValue("X-Upload-Id", "1234").Should().Be("1234");
    }

    [Fact]
    public async Task StreamingUploadExceedsDefault64KiBBodyLimitAndEnforcesExtensionMatch()
    {
        using var factory = CreateFactory(replaceWithCleanFakeScanner: true);
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("http://localhost"),
                HandleCookies = true,
            });

        // 1. Obtain hardened demo cookie
        using (var sessionReq = new HttpRequestMessage(HttpMethod.Post, "/demo/session"))
        {
            sessionReq.Headers.Add("X-Upload-Demo", "1");
            using var sessionRes = await client.SendAsync(sessionReq, TestContext.Current.CancellationToken);
            sessionRes.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        // 2. Upload a 128 KiB plain-text file (larger than Kestrel's 64 KiB DefaultMaxRequestBodySize!)
        var payload = Encoding.UTF8.GetBytes(new string('A', 128 * 1024));
        using (var form = new MultipartFormDataContent())
        {
            var fileContent = new ByteArrayContent(payload);
            fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse("text/plain");
            form.Add(fileContent, "files", "report.txt");

            using var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/uploads/stream") { Content = form };
            uploadReq.Headers.Add("X-Upload-Id", Guid.NewGuid().ToString("D"));
            using var uploadRes = await client.SendAsync(uploadReq, TestContext.Current.CancellationToken);

            uploadRes.StatusCode.Should().Be(HttpStatusCode.OK);
            uploadRes.Headers.CacheControl.Should().NotBeNull();
            uploadRes.Headers.CacheControl!.NoStore.Should().BeTrue();
            uploadRes.Headers.GetValues("X-Content-Type-Options").Should().Contain("nosniff");
        }

        // 3. Extension mismatch (plain text renamed to .pdf) must be rejected with 415!
        using (var badForm = new MultipartFormDataContent())
        {
            var spoofed = new ByteArrayContent(Encoding.UTF8.GetBytes("Just plain text pretending to be PDF"));
            spoofed.Headers.ContentType = MediaTypeHeaderValue.Parse("application/pdf");
            badForm.Add(spoofed, "files", "spoofed.pdf");

            using var badReq = new HttpRequestMessage(HttpMethod.Post, "/uploads/stream") { Content = badForm };
            badReq.Headers.Add("X-Upload-Id", Guid.NewGuid().ToString("D"));
            using var badRes = await client.SendAsync(badReq, TestContext.Current.CancellationToken);

            badRes.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
        }
    }

    [Fact]
    public async Task HealthProbesReturnMinimalSanitizedJsonWithoutLeakingPaths()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("http://localhost"),
            });

        using var liveRes = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
        liveRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var liveBody = await liveRes.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        liveBody.Should().Be("{\"status\":\"Healthy\"}");

        using var readyRes = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        readyRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var readyBody = await readyRes.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        readyBody.Should().Be("{\"status\":\"Healthy\"}");
        readyBody.Should().NotContain(_tempRoot);
    }

    private UploadApiWebApplicationFactory CreateFactory(
        string environment = "Development",
        IDictionary<string, string?>? extraConfig = null,
        bool replaceWithCleanFakeScanner = false,
        Action<IServiceCollection>? configureServices = null,
        Action? beforeHostStart = null)
    {
        Directory.CreateDirectory(_tempRoot);
        return new UploadApiWebApplicationFactory(
            builder =>
            {
                builder.UseEnvironment(environment);
                builder.ConfigureAppConfiguration((
                    _,
                    config) =>
                {
                    var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Uploads:DataRoot"] = _tempRoot,
                    };
                    if (extraConfig is not null)
                    {
                        foreach (var kv in extraConfig)
                        {
                            values[kv.Key] = kv.Value;
                        }
                    }

                    config.AddInMemoryCollection(values);
                });

                if (replaceWithCleanFakeScanner)
                {
                    builder.ConfigureServices(services =>
                    {
                        services.AddFileTransfer(ft => ft
                            .ReplacePipeline(
                                "demo",
                                p => p
                                    .UseStaging("shared")
                                    .AllowMimeTypes("text/plain", "image/png", "application/pdf")
                                    .RequireMimeExtensionMatch()
                                    .UseLibmagicMimeDetector()
                                    .UseScanner(_ => new FakeCleanScanner())));
                    });
                }

                if (configureServices is not null)
                {
                    builder.ConfigureServices(configureServices);
                }
            },
            beforeHostStart);
    }

    private sealed class FakeCleanScanner : IUploadScanner
    {
        public long MaximumFileBytes => 25L * 1024 * 1024;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(ScanVerdict.Clean);
    }

    private sealed class ThrowingUploadStorage : IUploadStorage
    {
        public Task<StorageReceipt> StoreAsync(
            ValidatedUpload file,
            Stream source,
            CancellationToken cancellationToken) =>
            throw new IOException("SUPER_SECRET_INTERNAL_PATH: /srv/private/storage failure");

        public Task DeleteAsync(
            StorageReceipt receipt,
            CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
