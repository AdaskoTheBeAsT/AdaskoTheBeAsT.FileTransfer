namespace UploadApi.Options;

public sealed class UploadsStorageSettings
{
    public const string SectionName = "Uploads";

    public string DataRoot { get; set; } = "sample-data";

    public string? StagingDirectory { get; set; }

    public string? QuarantineDirectory { get; set; }

    /// <summary>
    /// Alias for <see cref="QuarantineDirectory"/> so deployments can name the preliminary store
    /// either <c>Uploads:IntermediateDirectory</c> or <c>Uploads:QuarantineDirectory</c>.
    /// </summary>
    public string? IntermediateDirectory { get; set; }

    public string? FinalDirectory { get; set; }
}
