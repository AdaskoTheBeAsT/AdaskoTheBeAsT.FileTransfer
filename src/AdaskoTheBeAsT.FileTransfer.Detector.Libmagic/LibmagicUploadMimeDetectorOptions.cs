namespace AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;

public sealed class LibmagicUploadMimeDetectorOptions
{
    public const int DefaultInspectionBytes = 64 * 1024;
    public const int MaximumInspectionBytes = 1024 * 1024;

    /// <summary>Maximum bytes to inspect, between 1 and 1 MiB.</summary>
    public int InspectionBytes { get; init; } = DefaultInspectionBytes;
}
