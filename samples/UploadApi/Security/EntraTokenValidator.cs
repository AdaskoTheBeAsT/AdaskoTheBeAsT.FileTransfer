using System.Security.Claims;
using UploadApi.Options;

namespace UploadApi.Security;

/// <summary>
/// Enforces tenant pinning, authorized client application (<c>azp</c>/<c>appid</c>) allow-listing,
/// delegated scope/app-role checks, and <see cref="ClaimTypes.NameIdentifier"/> normalization for Entra ID principals.
/// </summary>
public static class EntraTokenValidator
{
    private const string ObjectIdentifierClaimUri =
        "http://schemas.microsoft.com/identity/claims/objectidentifier";

    private const string TenantIdClaimUri =
        "http://schemas.microsoft.com/identity/claims/tenantid";

    private const string ScopeClaimUri =
        "http://schemas.microsoft.com/identity/claims/scope";

    public static string? ValidateJwtPrincipal(
        ClaimsPrincipal? principal,
        EntraSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (principal?.Identity is not ClaimsIdentity identity || !identity.IsAuthenticated)
        {
            return "Token did not contain an authenticated identity.";
        }

        var tenantFailure = ValidateTenantClaim(principal, settings);
        if (tenantFailure is not null)
        {
            return tenantFailure;
        }

        if (settings.EnforceAllowedClientIds)
        {
            var allowedClients = ResolveAllowedClientIds(settings);
            if (allowedClients.Count > 0)
            {
                var callerClientId = principal.FindFirstValue("azp")
                    ?? principal.FindFirstValue("appid");
                if (string.IsNullOrWhiteSpace(callerClientId)
                    || !allowedClients.Contains(callerClientId.Trim()))
                {
                    return "Token caller client application is not in the configured allow-list.";
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(settings.RequiredScope))
        {
            var requiredScope = ExtractShortScopeName(settings.RequiredScope);
            if (!HasScopeOrRole(principal, requiredScope))
            {
                return $"Token is missing required scope '{requiredScope}'.";
            }
        }

        EnsureNameIdentifier(identity);
        return null;
    }

    public static string? ValidateOidcPrincipal(
        ClaimsPrincipal? principal,
        EntraSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (principal?.Identity is not ClaimsIdentity identity || !identity.IsAuthenticated)
        {
            return "OIDC sign-in did not produce an authenticated identity.";
        }

        var tenantFailure = ValidateTenantClaim(principal, settings);
        if (tenantFailure is not null)
        {
            return tenantFailure;
        }

        EnsureNameIdentifier(identity);
        return null;
    }

    internal static string ExtractShortScopeName(string requiredScope)
    {
        var trimmed = requiredScope.Trim();
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var lastSlash = trimmed.LastIndexOf('/');
        if (lastSlash < 0 || lastSlash == trimmed.Length - 1)
        {
            return trimmed;
        }

        return trimmed[(lastSlash + 1)..].Trim();
    }

    internal static HashSet<string> ResolveAllowedClientIds(EntraSettings settings)
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(settings.FrontendClientId))
        {
            allowed.Add(settings.FrontendClientId.Trim());
        }

        foreach (var clientId in settings.AllowedClientIds)
        {
            if (!string.IsNullOrWhiteSpace(clientId))
            {
                allowed.Add(clientId.Trim());
            }
        }

        return allowed;
    }

    private static string? ValidateTenantClaim(
        ClaimsPrincipal principal,
        EntraSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.TenantId))
        {
            return "Server Entra:TenantId is not configured.";
        }

        var tokenTenantId = principal.FindFirstValue("tid")
            ?? principal.FindFirstValue(TenantIdClaimUri);

        if (string.IsNullOrWhiteSpace(tokenTenantId)
            || !string.Equals(tokenTenantId.Trim(), settings.TenantId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return "Token tenant does not match the configured Entra tenant.";
        }

        return null;
    }

    private static bool HasScopeOrRole(
        ClaimsPrincipal principal,
        string requiredScope)
    {
        foreach (var claim in principal.Claims)
        {
            if (string.Equals(claim.Type, "scp", StringComparison.Ordinal)
                || string.Equals(claim.Type, ScopeClaimUri, StringComparison.Ordinal))
            {
                var scopes = claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (scopes.Any(s => string.Equals(s, requiredScope, StringComparison.Ordinal)))
                {
                    return true;
                }
            }
            else if ((string.Equals(claim.Type, "roles", StringComparison.Ordinal)
                      || string.Equals(claim.Type, ClaimTypes.Role, StringComparison.Ordinal))
                     && string.Equals(claim.Value.Trim(), requiredScope, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void EnsureNameIdentifier(ClaimsIdentity identity)
    {
        if (!string.IsNullOrWhiteSpace(identity.FindFirst(ClaimTypes.NameIdentifier)?.Value))
        {
            return;
        }

        var fallbackId = identity.FindFirst("oid")?.Value
            ?? identity.FindFirst(ObjectIdentifierClaimUri)?.Value
            ?? identity.FindFirst("sub")?.Value;

        if (!string.IsNullOrWhiteSpace(fallbackId))
        {
            identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, fallbackId.Trim()));
        }
    }
}
