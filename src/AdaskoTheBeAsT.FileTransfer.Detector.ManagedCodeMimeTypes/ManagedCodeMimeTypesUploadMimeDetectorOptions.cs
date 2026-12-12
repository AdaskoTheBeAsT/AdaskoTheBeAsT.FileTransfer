namespace AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes;

/// <summary>Configuration for <see cref="ManagedCodeMimeTypesUploadMimeDetector"/>.</summary>
public sealed class ManagedCodeMimeTypesUploadMimeDetectorOptions
{
    public const int DefaultInspectionBytes = 1024 * 1024;
    public const int MaximumInspectionBytes = 4 * 1024 * 1024;

    /// <summary>Maximum number of bytes read while inspecting content headers and container metadata.
    /// Defaults to 1 MiB and is capped at 4 MiB.</summary>
    public int InspectionBytes { get; init; } = DefaultInspectionBytes;
}
