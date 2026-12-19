using System.Text.Json.Serialization;

namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Unified wire payload for per-MIME-detector progress updates across SignalR, SSE, and custom transports.</summary>
public sealed record UploadMimeDetectorProgressEvent(
    [property: JsonPropertyName("operationId")]
    Guid OperationId,
    [property: JsonPropertyName("fileNumber")]
    int FileNumber,
    [property: JsonPropertyName("detectorName")]
    string DetectorName,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("mimeType")]
    string? MimeType,
    [property: JsonPropertyName("extension")]
    string? Extension,
    [property: JsonPropertyName("extensionMatchesMimeType")]
    bool? ExtensionMatchesMimeType,
    [property: JsonPropertyName("error")] string? Error)
{
    public static UploadMimeDetectorProgressEvent From(
        Guid operationId,
        UploadMimeDetectorProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return new UploadMimeDetectorProgressEvent(
            operationId,
            progress.FileNumber,
            progress.DetectorName,
            progress.Status.ToString(),
            progress.MimeType,
            progress.Extension,
            progress.ExtensionMatchesMimeType,
            progress.Error);
    }
}
