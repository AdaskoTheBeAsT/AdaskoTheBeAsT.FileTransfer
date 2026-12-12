namespace UploadApi.Options;

public sealed class RequestTimeoutsSettings
{
    public const string SectionName = "RequestTimeouts";

    public int DefaultSeconds { get; set; } = 30;

    public int UploadSeconds { get; set; } = 300;
}
