using System.Net.Http.Headers;

namespace AdaskoTheBeAsT.FileTransfer;

public sealed class UploadMimePolicy
{
    private readonly IUploadMimeDetector _detector;
    private readonly HashSet<string> _allowed;
    private readonly bool _requireExtensionMatch;

    public UploadMimePolicy(
        IUploadMimeDetector detector,
        UploadMimePolicyOptions options)
    {
        ArgumentNullException.ThrowIfNull(detector);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.AllowedMimeTypes);
        _detector = detector;
        _requireExtensionMatch = options.RequireExtensionMatch;
        _allowed = new(StringComparer.OrdinalIgnoreCase);
        foreach (var value in options.AllowedMimeTypes)
        {
            if (!MediaTypeHeaderValue.TryParse(value, out var type) || type.Parameters.Count != 0
                                                                    || type.MediaType is not { } mediaType ||
                                                                    mediaType.Contains('*'))
            {
                throw new ArgumentException(
                    "Configure exact media types without parameters or wildcards.",
                    nameof(options));
            }

            _allowed.Add(mediaType);
        }

        if (_allowed.Count == 0)
        {
            throw new ArgumentException("Configure at least one allowed MIME type.", nameof(options));
        }
    }

    internal async Task<UploadMimeDetectionResult> DetectAndRequireAllowedAsync(
        Stream source,
        string? fileName,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = await _detector.DetectResultAsync(source, fileName, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (result.MimeType is null || !_allowed.Contains(result.MimeType))
        {
            throw new UploadRejectedException(UploadError.MimeNotAllowed, "The detected MIME type is not allowed.");
        }

        if (_requireExtensionMatch && result.ExtensionMatchesMimeType != true)
        {
            throw new UploadRejectedException(
                UploadError.MimeNotAllowed,
                "The file extension does not match the detected MIME type.");
        }

        return result;
    }
}
