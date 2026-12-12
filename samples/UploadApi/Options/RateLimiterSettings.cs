namespace UploadApi.Options;

public sealed class RateLimiterSettings
{
    public const string SectionName = "RateLimiter";

    public bool Enabled { get; set; } = true;

    public UploadRateLimitRule Upload { get; set; } = new();

    public SessionRateLimitRule Session { get; set; } = new();
}

public sealed class UploadRateLimitRule
{
    public int PermitLimit { get; set; } = 60;

    public int WindowSeconds { get; set; } = 60;

    public int ConcurrencyLimit { get; set; } = 8;

    public int QueueLimit { get; set; } = 4;
}

public sealed class SessionRateLimitRule
{
    public int PermitLimit { get; set; } = 20;

    public int WindowSeconds { get; set; } = 60;

    public int QueueLimit { get; set; }
}
