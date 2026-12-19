namespace UploadApi.Security;

internal static class UploadApiSecurityConstants
{
    public const string AuthenticationScheme = "UploadDemo";
    public const string DynamicAuthenticationScheme = "EntraDynamic";
    public const string CsrfHeaderName = "X-CSRF";
    public const string UploadAuthorizationPolicy = "upload";
    public const string CorsPolicyName = "UploadApiCors";
    public const string UploadRateLimitPolicy = "UploadRateLimit";
    public const string SessionRateLimitPolicy = "SessionRateLimit";
    public const string UploadTimeoutPolicy = "UploadTimeout";
    public const string CorrelationIdHeaderName = "X-Correlation-ID";
    public const string CorrelationIdItemKey = "UploadApi.CorrelationId";
}
