using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using UploadApi.Options;
using UploadApi.Security;

namespace UploadApi.Extensions;

internal static class EntraAuthenticationExtensions
{
    public static EntraSettings AddUploadApiAuthenticationAndAuthorization(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var settings = new EntraSettings();
        builder.Configuration.GetSection(EntraSettings.SectionName).Bind(settings);

        builder.Services
            .AddOptions<EntraSettings>()
            .BindConfiguration(EntraSettings.SectionName)
            .Validate(
                IsValidEntraSettings,
                "When Entra:Enabled is true, Entra:Instance (HTTPS), Entra:TenantId, Entra:ApiClientId, and (for BFF mode) Entra:ApiClientSecret or Entra:ApiClientSecretFile must be configured.")
            .ValidateOnStart();

        if (!settings.Enabled)
        {
            ConfigureDemoCookieAuthentication(builder);
            ConfigureUploadAuthorization(builder);
            return settings;
        }

        if (!IsValidEntraSettings(settings))
        {
            throw new InvalidOperationException(
                "Invalid Entra configuration: Instance must be HTTPS, TenantId and ApiClientId are required, and BFF cookie mode requires ApiClientSecret or ApiClientSecretFile.");
        }

        if (!string.IsNullOrWhiteSpace(settings.DataProtectionKeysDirectory))
        {
            var keysDir = Path.GetFullPath(
                settings.DataProtectionKeysDirectory.Trim(),
                builder.Environment.ContentRootPath);
            Directory.CreateDirectory(keysDir);
            builder.Services.AddDataProtection()
                .PersistKeysToFileSystem(new DirectoryInfo(keysDir))
                .SetApplicationName("UploadApi");
        }

        var authBuilder = builder.Services
            .AddAuthentication(options =>
            {
                options.DefaultScheme = UploadApiSecurityConstants.DynamicAuthenticationScheme;
                options.DefaultAuthenticateScheme = UploadApiSecurityConstants.DynamicAuthenticationScheme;
                options.DefaultChallengeScheme = UploadApiSecurityConstants.DynamicAuthenticationScheme;
            })
            .AddPolicyScheme(
                UploadApiSecurityConstants.DynamicAuthenticationScheme,
                "Entra ID BFF Cookie / JWT Bearer selector",
                options =>
                {
                    options.ForwardDefaultSelector = context => SelectEntraScheme(context, settings);
                });

        var normalizedInstance = settings.Instance.Trim().TrimEnd('/');
        var tenantId = settings.TenantId.Trim();
        var authority = $"{normalizedInstance}/{tenantId}/v2.0";

        if (settings.UsesBffCookie)
        {
            var resolvedSecret = EntraSecretResolver.ResolveApiClientSecret(settings)
                ?? throw new InvalidOperationException(
                    "Entra BFF OIDC mode requires Entra:ApiClientSecretFile or Entra:ApiClientSecret.");

            authBuilder.AddCookie(UploadApiSecurityConstants.AuthenticationScheme);
            ConfigureSessionCookieOptions(builder, "__Host-Adasko.UploadEntra", "Adasko.UploadEntra");

            authBuilder.AddOpenIdConnect(
                OpenIdConnectDefaults.AuthenticationScheme,
                options =>
                {
                    options.SignInScheme = UploadApiSecurityConstants.AuthenticationScheme;
                    options.Authority = authority;
                    options.ClientId = settings.ApiClientId.Trim();
                    options.ClientSecret = resolvedSecret;
                    options.ResponseType = OpenIdConnectResponseType.Code;

                    // Query response mode allows SameSite=Lax correlation/nonce cookies on http://localhost
                    // without requiring SameSite=None; Secure while keeping PKCE and strict session cookies.
                    options.ResponseMode = OpenIdConnectResponseMode.Query;
                    options.UsePkce = true;
                    options.RequireHttpsMetadata = true;
                    options.SaveTokens = false;
                    options.GetClaimsFromUserInfoEndpoint = false;
                    options.MapInboundClaims = true;
                    options.CallbackPath = string.IsNullOrWhiteSpace(settings.CallbackPath)
                        ? "/signin-oidc"
                        : settings.CallbackPath.Trim();
                    options.SignedOutCallbackPath = string.IsNullOrWhiteSpace(settings.SignedOutCallbackPath)
                        ? "/signout-callback-oidc"
                        : settings.SignedOutCallbackPath.Trim();

                    options.Scope.Clear();
                    foreach (var scope in settings.BffScopes)
                    {
                        if (!string.IsNullOrWhiteSpace(scope))
                        {
                            options.Scope.Add(scope.Trim());
                        }
                    }

                    if (options.Scope.Count == 0)
                    {
                        options.Scope.Add("openid");
                        options.Scope.Add("profile");
                    }

                    options.CorrelationCookie.HttpOnly = true;
                    options.CorrelationCookie.IsEssential = true;
                    options.CorrelationCookie.SameSite = SameSiteMode.Lax;

                    options.NonceCookie.HttpOnly = true;
                    options.NonceCookie.IsEssential = true;
                    options.NonceCookie.SameSite = SameSiteMode.Lax;

                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidIssuers = [authority],
                        ValidateAudience = true,
                        ValidAudiences = [settings.ApiClientId.Trim()],
                        ValidateLifetime = true,
                        ClockSkew = TimeSpan.FromMinutes(2),
                        NameClaimType = "name",
                    };

                    options.Events = new OpenIdConnectEvents
                    {
                        OnTokenValidated = context =>
                        {
                            var failure = EntraTokenValidator.ValidateOidcPrincipal(context.Principal, settings);
                            if (failure is not null)
                            {
                                context.Fail(failure);
                            }

                            return Task.CompletedTask;
                        },
                        OnRemoteFailure = context =>
                        {
                            context.HandleResponse();
                            context.Response.Redirect("/?mode=live&authError=oidc_failed");
                            return Task.CompletedTask;
                        },
                    };
                });

            builder.Services
                .AddOptions<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme)
                .Configure<Microsoft.Extensions.Options.IOptions<HttpsSettings>>((
                    options,
                    httpsOptions) =>
                {
                    var requireHttps = httpsOptions.Value.EnableHsts || httpsOptions.Value.EnableHttpsRedirection;
                    var policy = requireHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
                    options.CorrelationCookie.SecurePolicy = policy;
                    options.NonceCookie.SecurePolicy = policy;
                });
        }

        if (settings.UsesJwtBearer)
        {
            var validAudiences = BuildValidAudiences(settings);
            var validIssuers = new[]
            {
                authority,
                $"https://sts.windows.net/{tenantId}/",
            };

            authBuilder.AddJwtBearer(
                JwtBearerDefaults.AuthenticationScheme,
                options =>
                {
                    options.Authority = authority;
                    options.RequireHttpsMetadata = true;
                    options.MapInboundClaims = true;
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidIssuers = validIssuers,
                        ValidateAudience = true,
                        ValidAudiences = validAudiences,
                        ValidateLifetime = true,
                        ValidateIssuerSigningKey = true,
                        ClockSkew = TimeSpan.FromMinutes(2),
                        NameClaimType = "name",
                    };

                    options.Events = new JwtBearerEvents
                    {
                        OnMessageReceived = context =>
                        {
                            // Restrict query-string access tokens strictly to SignalR WebSocket upgrades on /hubs/uploads.
                            var accessToken = context.Request.Query["access_token"];
                            if (!string.IsNullOrEmpty(accessToken)
                                && context.HttpContext.Request.Path.StartsWithSegments("/hubs/uploads"))
                            {
                                context.Token = accessToken;
                            }

                            return Task.CompletedTask;
                        },
                        OnTokenValidated = context =>
                        {
                            var failure = EntraTokenValidator.ValidateJwtPrincipal(context.Principal, settings);
                            if (failure is not null)
                            {
                                context.Fail(failure);
                            }

                            return Task.CompletedTask;
                        },
                    };
                });
        }

        ConfigureUploadAuthorization(builder);
        return settings;
    }

    public static void MapUploadApiAuthEndpoints(
        this WebApplication app,
        EntraSettings entraSettings)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(entraSettings);

        app.MapGet(
            "/auth/config",
            () =>
            {
                var apiScope = BuildFullApiScope(entraSettings);
                return Results.Ok(
                    new
                    {
                        entraEnabled = entraSettings.Enabled,
                        mode = entraSettings.Enabled ? entraSettings.Mode.ToString().ToLowerInvariant() : "demo",
                        tenantId = entraSettings.Enabled ? entraSettings.TenantId.Trim() : string.Empty,
                        frontendClientId = entraSettings.Enabled ? entraSettings.FrontendClientId.Trim() : string.Empty,
                        apiScope,
                    });
            }).AllowAnonymous();

        app.MapGet(
            "/auth/me",
            (HttpContext context) =>
            {
                if (context.User.Identity?.IsAuthenticated != true)
                {
                    return Results.Ok(
                        new
                        {
                            authenticated = false,
                            userId = (string?)null,
                            displayName = (string?)null,
                            authenticationType = (string?)null,
                        });
                }

                var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
                var displayName = context.User.FindFirstValue("name")
                    ?? context.User.FindFirstValue("preferred_username")
                    ?? context.User.FindFirstValue(ClaimTypes.Email)
                    ?? userId;

                return Results.Ok(
                    new
                    {
                        authenticated = true,
                        userId,
                        displayName,
                        authenticationType = context.User.Identity.AuthenticationType,
                    });
            }).AllowAnonymous();

        if (!entraSettings.Enabled)
        {
            app.MapPost(
                "/demo/session",
                async Task<IResult> (HttpContext context) =>
                {
                    // This is local demo authentication, not an identity provider. No CORS policy permits other sites to send this header.
                    if (context.Request.Headers["X-Upload-Demo"] is not { Count: 1 } value || value[0] != "1")
                    {
                        return Results.BadRequest();
                    }

                    if (context.Request.ContentLength is > 0)
                    {
                        return Results.BadRequest();
                    }

                    if (context.User.Identity?.IsAuthenticated != true)
                    {
                        var identity = new ClaimsIdentity(
                            [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString("D"))],
                            UploadApiSecurityConstants.AuthenticationScheme);
                        await context.SignInAsync(
                            UploadApiSecurityConstants.AuthenticationScheme,
                            new ClaimsPrincipal(identity)).ConfigureAwait(false);
                    }

                    return Results.NoContent();
                }).RequireRateLimiting(UploadApiSecurityConstants.SessionRateLimitPolicy);

            return;
        }

        if (entraSettings.UsesBffCookie)
        {
            app.MapGet(
                "/auth/login",
                (string? returnUrl) =>
                {
                    var safeReturnUrl = EntraReturnUrlValidator.SanitizeLocalReturnUrl(returnUrl);
                    return Results.Challenge(
                        new AuthenticationProperties { RedirectUri = safeReturnUrl },
                        [OpenIdConnectDefaults.AuthenticationScheme]);
                })
                .AllowAnonymous()
                .RequireRateLimiting(UploadApiSecurityConstants.SessionRateLimitPolicy);

            app.MapPost(
                "/auth/logout",
                async Task<IResult> (HttpContext context) =>
                {
                    if (context.Request.Headers[UploadApiSecurityConstants.CsrfHeaderName] is not { Count: 1 } value
                        || !string.Equals(value[0], "1", StringComparison.Ordinal))
                    {
                        return Results.BadRequest();
                    }

                    await context.SignOutAsync(UploadApiSecurityConstants.AuthenticationScheme)
                        .ConfigureAwait(false);
                    return Results.NoContent();
                })
                .AllowAnonymous()
                .RequireRateLimiting(UploadApiSecurityConstants.SessionRateLimitPolicy);
        }
    }

    internal static bool IsValidEntraSettings(EntraSettings settings)
    {
        if (!settings.Enabled)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(settings.Instance)
            || !Uri.TryCreate(settings.Instance.Trim(), UriKind.Absolute, out var instanceUri)
            || !string.Equals(instanceUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(settings.TenantId)
            || string.IsNullOrWhiteSpace(settings.ApiClientId))
        {
            return false;
        }

        if (settings.UsesBffCookie)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(EntraSecretResolver.ResolveApiClientSecret(settings)))
                {
                    return false;
                }
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        return true;
    }

    private static string SelectEntraScheme(
        HttpContext context,
        EntraSettings settings)
    {
        if (!settings.UsesBffCookie)
        {
            return JwtBearerDefaults.AuthenticationScheme;
        }

        if (!settings.UsesJwtBearer)
        {
            return UploadApiSecurityConstants.AuthenticationScheme;
        }

        var authorization = context.Request.Headers.Authorization.ToString();
        if (authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return JwtBearerDefaults.AuthenticationScheme;
        }

        if (context.Request.Path.StartsWithSegments("/hubs/uploads")
            && context.Request.Query.ContainsKey("access_token"))
        {
            return JwtBearerDefaults.AuthenticationScheme;
        }

        return UploadApiSecurityConstants.AuthenticationScheme;
    }

    private static void ConfigureDemoCookieAuthentication(WebApplicationBuilder builder)
    {
        builder.Services.AddAuthentication(UploadApiSecurityConstants.AuthenticationScheme)
            .AddCookie(UploadApiSecurityConstants.AuthenticationScheme);

        ConfigureSessionCookieOptions(builder, "__Host-Adasko.UploadDemo", "Adasko.UploadDemo");
    }

    private static void ConfigureSessionCookieOptions(
        WebApplicationBuilder builder,
        string httpsCookieName,
        string httpCookieName)
    {
        builder.Services
            .AddOptions<CookieAuthenticationOptions>(UploadApiSecurityConstants.AuthenticationScheme)
            .Configure<Microsoft.Extensions.Options.IOptions<HttpsSettings>>((
                options,
                httpsOptions) =>
            {
                var https = httpsOptions.Value;
                var requireHttpsCookie = https.EnableHsts || https.EnableHttpsRedirection;

                // Use the OWASP __Host- cookie prefix whenever HTTPS is enforced.
                options.Cookie.Name = requireHttpsCookie ? httpsCookieName : httpCookieName;
                options.Cookie.Path = "/";
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.HttpOnly = true;
                options.Cookie.IsEssential = true;
                options.Cookie.SecurePolicy = requireHttpsCookie
                    ? CookieSecurePolicy.Always
                    : CookieSecurePolicy.SameAsRequest;
                options.ExpireTimeSpan = TimeSpan.FromHours(1);
                options.SlidingExpiration = false;
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            });
    }

    private static void ConfigureUploadAuthorization(WebApplicationBuilder builder)
    {
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(
                UploadApiSecurityConstants.UploadAuthorizationPolicy,
                policy => policy.RequireAuthenticatedUser());
    }

    private static string[] BuildValidAudiences(EntraSettings settings)
    {
        var audiences = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            settings.ApiClientId.Trim(),
            $"api://{settings.ApiClientId.Trim()}",
        };

        if (!string.IsNullOrWhiteSpace(settings.Audience))
        {
            audiences.Add(settings.Audience.Trim());
        }

        return [.. audiences];
    }

    private static string BuildFullApiScope(EntraSettings settings)
    {
        if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.RequiredScope))
        {
            return string.Empty;
        }

        var scope = settings.RequiredScope.Trim();
        if (scope.Contains("://", StringComparison.Ordinal))
        {
            return scope;
        }

        var baseUri = !string.IsNullOrWhiteSpace(settings.Audience)
            ? settings.Audience.Trim().TrimEnd('/')
            : $"api://{settings.ApiClientId.Trim()}";
        return $"{baseUri}/{scope}";
    }
}
