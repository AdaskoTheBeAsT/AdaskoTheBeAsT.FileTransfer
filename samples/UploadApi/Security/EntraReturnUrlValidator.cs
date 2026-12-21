namespace UploadApi.Security;

/// <summary>
/// Validates interactive login redirect targets so <c>/auth/login?returnUrl=...</c>
/// can never become an open redirect.
/// </summary>
public static class EntraReturnUrlValidator
{
    public static string SanitizeLocalReturnUrl(string? returnUrl)
    {
        if (string.IsNullOrWhiteSpace(returnUrl))
        {
            return "/";
        }

        var candidate = returnUrl.Trim();
        if (candidate.Length > 256
            || !candidate.StartsWith('/')
            || candidate.StartsWith("//", StringComparison.Ordinal)
            || candidate.StartsWith("/\\", StringComparison.Ordinal)
            || candidate.Any(char.IsControl))
        {
            return "/";
        }

        return Uri.TryCreate(candidate, UriKind.Relative, out _)
            ? candidate
            : "/";
    }
}
