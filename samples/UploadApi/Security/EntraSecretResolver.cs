using UploadApi.Options;

namespace UploadApi.Security;

/// <summary>
/// Resolves confidential client secrets from mounted Docker/Kubernetes secret files first,
/// falling back to configuration only when no secret file path is provided.
/// </summary>
public static class EntraSecretResolver
{
    public static string? ResolveApiClientSecret(EntraSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!string.IsNullOrWhiteSpace(settings.ApiClientSecretFile))
        {
            var path = settings.ApiClientSecretFile.Trim();
            if (!File.Exists(path))
            {
                throw new InvalidOperationException(
                    $"Configured Entra:ApiClientSecretFile '{path}' does not exist.");
            }

            var content = File.ReadAllText(path).Trim();
            if (string.IsNullOrWhiteSpace(content))
            {
                throw new InvalidOperationException(
                    $"Configured Entra:ApiClientSecretFile '{path}' is empty.");
            }

            return content;
        }

        return string.IsNullOrWhiteSpace(settings.ApiClientSecret)
            ? null
            : settings.ApiClientSecret.Trim();
    }
}
