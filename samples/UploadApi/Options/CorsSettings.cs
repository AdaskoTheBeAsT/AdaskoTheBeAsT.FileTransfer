namespace UploadApi.Options;

public sealed class CorsSettings
{
    public const string SectionName = "Cors";

    public bool Enabled { get; set; }

    public IList<string> AllowedOrigins { get; } = [];

    public bool AllowCredentials { get; set; }

    public IList<string> AllowedMethods { get; set; } = ["GET", "POST", "DELETE"];

    public IList<string> AllowedHeaders { get; set; } =
    [
        "Authorization",
        "Content-Type",
        "X-Correlation-ID",
        "X-CSRF",
        "X-Upload-Id",
        "X-Upload-Manifest",
        "X-Upload-Demo",
        "X-Requested-With",
        "X-SignalR-User-Agent",
    ];
}
