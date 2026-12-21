using System.Text.Json.Serialization;

namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Per-detector MIME inspection outcome recorded alongside an <see cref="UploadMimeDetectionResult"/> or <see cref="ValidatedUpload"/>.</summary>
public sealed record UploadMimeDetectorOutcome(
    string DetectorName,
    [property: JsonConverter(typeof(JsonStringEnumConverter<UploadMimeDetectorStatus>))]
    UploadMimeDetectorStatus Status,
    string? MimeType = null,
    string? Extension = null,
    bool? ExtensionMatchesMimeType = null,
    string? Error = null);
