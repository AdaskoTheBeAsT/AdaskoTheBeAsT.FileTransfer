using FileSignatures;

namespace AdaskoTheBeAsT.FileTransfer.Detector.FileSignatures;

public sealed class FileSignaturesUploadMimeDetectorOptions
{
    public const int DefaultInspectionBytes = 1024 * 1024;
    public const int MaximumInspectionBytes = 4 * 1024 * 1024;
    public const int DefaultMaxOfficeOpenXmlManifestBytes = 256 * 1024;
    public const int MaximumOfficeOpenXmlManifestBytes = 1024 * 1024;

    /// <summary>Maximum total bytes read from the stream during detection, between 1 and 4 MiB.</summary>
    public int InspectionBytes { get; init; } = DefaultInspectionBytes;

    /// <summary>Maximum decompressed byte length allowed when validating an Office Open XML <c>[Content_Types].xml</c> manifest, between 1 and 1 MiB.</summary>
    public int MaxOfficeOpenXmlManifestBytes { get; init; } = DefaultMaxOfficeOpenXmlManifestBytes;

    /// <summary>Optional custom <see cref="FileFormat"/> definitions. When <see langword="null"/>, all built-in formats from <see cref="FileFormatLocator.GetFormats()"/> are used.</summary>
    public IReadOnlyCollection<FileFormat>? Formats { get; init; }
}
