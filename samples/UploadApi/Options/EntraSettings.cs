namespace UploadApi.Options;

public sealed class EntraSettings
{
    public const string SectionName = "Entra";

    public bool Enabled { get; set; }

    public EntraAuthMode Mode { get; set; } = EntraAuthMode.Both;

    public string Instance { get; set; } = "https://login.microsoftonline.com/";

    public string TenantId { get; set; } = string.Empty;

    public string ApiClientId { get; set; } = string.Empty;

    public string ApiClientSecret { get; set; } = string.Empty;

    public string ApiClientSecretFile { get; set; } = string.Empty;

    public string Audience { get; set; } = string.Empty;

    public string RequiredScope { get; set; } = string.Empty;

    public string FrontendClientId { get; set; } = string.Empty;

    public IList<string> AllowedClientIds { get; } = [];

    public bool EnforceAllowedClientIds { get; set; } = true;

    public IList<string> BffScopes { get; } = ["openid", "profile", "email"];

    public string CallbackPath { get; set; } = "/signin-oidc";

    public string SignedOutCallbackPath { get; set; } = "/signout-callback-oidc";

    public string DataProtectionKeysDirectory { get; set; } = string.Empty;

    public bool UsesBffCookie => Mode is EntraAuthMode.BffCookie or EntraAuthMode.Both;

    public bool UsesJwtBearer => Mode is EntraAuthMode.JwtBearer or EntraAuthMode.Both;
}
