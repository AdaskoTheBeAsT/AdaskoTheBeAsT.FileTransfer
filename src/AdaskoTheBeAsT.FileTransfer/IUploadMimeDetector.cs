using System.Text.Json.Serialization;

namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Result of content-based MIME and extension detection.</summary>
/// <param name="MimeType">The detected exact MIME media type (for example, <c>image/png</c>), or <see langword="null"/> if unrecognized.</param>
/// <param name="Extension">The canonical file extension for the detected content (normalized with a leading dot, for example <c>.png</c>), or <see langword="null"/> if unknown.</param>
/// <param name="ExtensionMatchesMimeType">
/// <see langword="true"/> when the supplied file name's extension matches <paramref name="MimeType"/>;
/// <see langword="false"/> when a file name was supplied and its extension is missing or does not match <paramref name="MimeType"/>;
/// <see langword="null"/> when no file name was supplied.
/// </param>
public sealed record UploadMimeDetectionResult(
    string? MimeType,
    string? Extension = null,
    bool? ExtensionMatchesMimeType = null)
{
    /// <summary>Per-detector MIME inspection outcomes when evaluated by a composite or policy; null when not recorded.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<UploadMimeDetectorOutcome>? Detectors { get; init; }
}

/// <summary>Identifies a MIME type and extension from content rather than file names or client headers.</summary>
public interface IUploadMimeDetector
{
    /// <summary>
    /// Reads from the current position and returns an exact media type, or <see langword="null"/> if unknown.
    /// The caller owns the stream and may rewind it after detection.
    /// </summary>
    ValueTask<string?> DetectAsync(
        Stream source,
        CancellationToken cancellationToken);

    /// <summary>
    /// Reads from the current position and returns the detected MIME type, canonical extension,
    /// and whether <paramref name="fileName"/>'s extension matches the detected MIME type.
    /// </summary>
    async ValueTask<UploadMimeDetectionResult> DetectResultAsync(
        Stream source,
        string? fileName = null,
        CancellationToken cancellationToken = default)
    {
        var mimeType = await DetectAsync(source, cancellationToken).ConfigureAwait(false);
        return UploadMimeExtensionMap.CreateResult(mimeType, fileName);
    }
}
