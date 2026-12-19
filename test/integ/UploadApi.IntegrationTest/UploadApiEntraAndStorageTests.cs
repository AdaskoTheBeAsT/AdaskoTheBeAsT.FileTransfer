using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using UploadApi.Options;
using UploadApi.Security;

namespace UploadApi.IntegrationTest;

public sealed class UploadApiEntraAndStorageTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "uploadapi-entra-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void EntraSecretResolver_LoadsAndTrimsDockerSecretFile()
    {
        Directory.CreateDirectory(_tempRoot);
        var secretFile = Path.Combine(_tempRoot, "entra_api_client_secret.txt");
        File.WriteAllText(secretFile, "  test-secret-value-123  \r\n");

        var settings = new EntraSettings
        {
            ApiClientSecretFile = secretFile,
            ApiClientSecret = "fallback-should-not-win",
        };

        var resolved = EntraSecretResolver.ResolveApiClientSecret(settings);
        resolved.Should().Be("test-secret-value-123");
    }

    [Fact]
    public void EntraSecretResolver_ThrowsWhenConfiguredFileDoesNotExist()
    {
        var settings = new EntraSettings
        {
            ApiClientSecretFile = Path.Combine(_tempRoot, "missing-secret.txt"),
        };

        var act = () => EntraSecretResolver.ResolveApiClientSecret(settings);
        act.Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData(null, "/")]
    [InlineData("", "/")]
    [InlineData("/", "/")]
    [InlineData("/?mode=live", "/?mode=live")]
    [InlineData("https://evil.example/phish", "/")]
    [InlineData("//evil.example/phish", "/")]
    [InlineData("/\\evil.example/phish", "/")]
    [InlineData("/ok\r\nSet-Cookie: bad=1", "/")]
    public void EntraReturnUrlValidator_BlocksOpenRedirectsAndAllowsLocalPaths(
        string? input,
        string expected)
    {
        EntraReturnUrlValidator.SanitizeLocalReturnUrl(input).Should().Be(expected);
    }

    [Fact]
    public void EntraTokenValidator_EnforcesTenantClientAllowListAndScope_AndPopulatesNameIdentifier()
    {
        var settings = new EntraSettings
        {
            Enabled = true,
            TenantId = "11111111-1111-1111-1111-111111111111",
            ApiClientId = "22222222-2222-2222-2222-222222222222",
            FrontendClientId = "33333333-3333-3333-3333-333333333333",
            RequiredScope = "Uploads.Write",
            EnforceAllowedClientIds = true,
        };

        var validPrincipal = CreatePrincipal(
            new Claim("tid", "11111111-1111-1111-1111-111111111111"),
            new Claim("azp", "33333333-3333-3333-3333-333333333333"),
            new Claim("scp", "openid Uploads.Write"),
            new Claim("oid", "44444444-4444-4444-4444-444444444444"));

        EntraTokenValidator.ValidateJwtPrincipal(validPrincipal, settings).Should().BeNull();
        validPrincipal.FindFirstValue(ClaimTypes.NameIdentifier)
            .Should().Be("44444444-4444-4444-4444-444444444444");

        var wrongTenant = CreatePrincipal(
            new Claim("tid", "99999999-9999-9999-9999-999999999999"),
            new Claim("azp", "33333333-3333-3333-3333-333333333333"),
            new Claim("scp", "Uploads.Write"));
        EntraTokenValidator.ValidateJwtPrincipal(wrongTenant, settings).Should().Contain("tenant");

        var wrongClient = CreatePrincipal(
            new Claim("tid", "11111111-1111-1111-1111-111111111111"),
            new Claim("azp", "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
            new Claim("scp", "Uploads.Write"));
        EntraTokenValidator.ValidateJwtPrincipal(wrongClient, settings).Should().Contain("allow-list");

        var missingScope = CreatePrincipal(
            new Claim("tid", "11111111-1111-1111-1111-111111111111"),
            new Claim("azp", "33333333-3333-3333-3333-333333333333"),
            new Claim("scp", "Other.Read"));
        EntraTokenValidator.ValidateJwtPrincipal(missingScope, settings).Should().Contain("Uploads.Write");

        // Full-URI RequiredScope (as copied from Entra Expose an API) must match the short JWT scp claim.
        var fullUriSettings = new EntraSettings
        {
            Enabled = true,
            TenantId = settings.TenantId,
            ApiClientId = settings.ApiClientId,
            FrontendClientId = settings.FrontendClientId,
            RequiredScope = "api://22222222-2222-2222-2222-222222222222/access_as_user",
            EnforceAllowedClientIds = true,
        };
        var accessAsUserPrincipal = CreatePrincipal(
            new Claim("tid", settings.TenantId),
            new Claim("azp", settings.FrontendClientId),
            new Claim("scp", "access_as_user"),
            new Claim("oid", "44444444-4444-4444-4444-444444444444"));
        EntraTokenValidator.ValidateJwtPrincipal(accessAsUserPrincipal, fullUriSettings).Should().BeNull();
        EntraTokenValidator.ValidateJwtPrincipal(missingScope, fullUriSettings).Should().Contain("access_as_user");
    }

    [Fact]
    public async Task EntraEnabled_DisablesDemoSession_ExposesOnlyPublicAuthConfig_AndCreatesExplicitStoreDirsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_tempRoot);
        var secretFile = Path.Combine(_tempRoot, "entra_api_client_secret.txt");
        await File.WriteAllTextAsync(secretFile, "super-secret-must-never-leak", ct);

        var stagingDir = Path.Combine(_tempRoot, "custom-staging");
        var intermediateDir = Path.Combine(_tempRoot, "custom-intermediate");
        var finalDir = Path.Combine(_tempRoot, "custom-final");
        var keysDir = Path.Combine(_tempRoot, "custom-keys");

        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("Uploads:StagingDirectory", stagingDir);
                builder.UseSetting("Uploads:IntermediateDirectory", intermediateDir);
                builder.UseSetting("Uploads:FinalDirectory", finalDir);
                builder.UseSetting("Entra:Enabled", "true");
                builder.UseSetting("Entra:Mode", "Both");
                builder.UseSetting("Entra:TenantId", "11111111-1111-1111-1111-111111111111");
                builder.UseSetting("Entra:ApiClientId", "22222222-2222-2222-2222-222222222222");
                builder.UseSetting("Entra:ApiClientSecretFile", secretFile);
                builder.UseSetting("Entra:FrontendClientId", "33333333-3333-3333-3333-333333333333");
                builder.UseSetting("Entra:RequiredScope", "Uploads.Write");
                builder.UseSetting("Entra:DataProtectionKeysDirectory", keysDir);
            });

        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                BaseAddress = new Uri("http://localhost"),
            });

        // /demo/session must not exist when Entra auth is enabled.
        using (var demoReq = new HttpRequestMessage(HttpMethod.Post, "/demo/session"))
        {
            demoReq.Headers.Add("X-Upload-Demo", "1");
            using var demoRes = await client.SendAsync(demoReq, ct);
            demoRes.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        // /auth/config must expose only non-secret public metadata and never leak ApiClientSecret.
        using (var cfgRes = await client.GetAsync("/auth/config", ct))
        {
            cfgRes.StatusCode.Should().Be(HttpStatusCode.OK);
            cfgRes.Headers.CacheControl.Should().NotBeNull();
            cfgRes.Headers.CacheControl.NoStore.Should().BeTrue();
            var body = await cfgRes.Content.ReadAsStringAsync(ct);
            body.Should().NotContain("super-secret-must-never-leak");
            using var doc = JsonDocument.Parse(body);
            doc.RootElement.GetProperty("entraEnabled").GetBoolean().Should().BeTrue();
            doc.RootElement.GetProperty("mode").GetString().Should().Be("both");
            doc.RootElement.GetProperty("frontendClientId").GetString()
                .Should().Be("33333333-3333-3333-3333-333333333333");
            doc.RootElement.GetProperty("apiScope").GetString()
                .Should().Be("api://22222222-2222-2222-2222-222222222222/Uploads.Write");
        }

        // /auth/me returns unauthenticated JSON rather than redirecting.
        using (var meRes = await client.GetAsync("/auth/me", ct))
        {
            meRes.StatusCode.Should().Be(HttpStatusCode.OK);
            using var doc = JsonDocument.Parse(await meRes.Content.ReadAsStringAsync(ct));
            doc.RootElement.GetProperty("authenticated").GetBoolean().Should().BeFalse();
        }

        // Unauthenticated upload returns 401 (never redirects API calls to Entra login HTML).
        using (var uploadRes = await client.PostAsync("/uploads/form", new MultipartFormDataContent(), ct))
        {
            uploadRes.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        // Logout without X-CSRF: 1 header fails closed with 400.
        using (var logoutRes = await client.PostAsync("/auth/logout", content: null, ct))
        {
            logoutRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        // Readiness probe initializes the explicit staging, intermediate, and final folders.
        using (var readyRes = await client.GetAsync("/health/ready", ct))
        {
            readyRes.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        Directory.Exists(stagingDir).Should().BeTrue();
        Directory.Exists(intermediateDir).Should().BeTrue();
        Directory.Exists(finalDir).Should().BeTrue();
        Directory.Exists(keysDir).Should().BeTrue();
    }

    private static ClaimsPrincipal CreatePrincipal(params Claim[] claims) =>
        new(new ClaimsIdentity(claims, "Bearer"));
}
