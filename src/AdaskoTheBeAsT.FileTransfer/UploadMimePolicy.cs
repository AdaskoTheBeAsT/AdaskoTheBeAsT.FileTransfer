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

    internal Task<UploadMimeDetectionResult> DetectAndRequireAllowedAsync(
        Stream source,
        string? fileName,
        CancellationToken token) =>
        DetectAndRequireAllowedAsync(source, fileName, fileNumber: 1, progress: null, token);

    internal async Task<UploadMimeDetectionResult> DetectAndRequireAllowedAsync(
        Stream source,
        string? fileName,
        int fileNumber,
        IUploadProgress? progress,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = await DetectWithProgressAsync(source, fileName, fileNumber, progress, token)
            .ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (result.MimeType is null || !_allowed.Contains(result.MimeType))
        {
            throw new UploadRejectedException(UploadError.MimeNotAllowed, "The detected MIME type is not allowed.")
            {
                MimeDetectors = result.Detectors,
            };
        }

        if (_requireExtensionMatch && result.ExtensionMatchesMimeType != true)
        {
            throw new UploadRejectedException(
                UploadError.MimeNotAllowed,
                "The file extension does not match the detected MIME type.")
            {
                MimeDetectors = result.Detectors,
            };
        }

        return result;
    }

    private async ValueTask<UploadMimeDetectionResult> DetectWithProgressAsync(
        Stream source,
        string? fileName,
        int fileNumber,
        IUploadProgress? progress,
        CancellationToken token)
    {
        if (_detector is IProgressReportingUploadMimeDetector reportingDetector)
        {
            using var gate = progress is IUploadMimeDetectorProgress ? new SemaphoreSlim(1, 1) : null;
            var callback = UploadComponentProgressHelper.CreateSerializedDetectorCallback(progress, fileNumber, gate);
            return await reportingDetector
                .DetectResultAsync(source, fileName, callback, token)
                .ConfigureAwait(false);
        }

        var detectorName = UploadComponentProgressHelper.ResolveDetectorName(_detector);
        await UploadPipeline.ReportMimeDetectorAsync(
            progress,
            new UploadMimeDetectorProgress(fileNumber, detectorName, UploadMimeDetectorStatus.InProgress),
            token).ConfigureAwait(false);

        try
        {
            var result = await _detector.DetectResultAsync(source, fileName, token).ConfigureAwait(false);
            var normalizedMime = string.IsNullOrWhiteSpace(result.MimeType) ? null : result.MimeType.Trim();
            var outcome = new UploadMimeDetectorOutcome(
                detectorName,
                UploadMimeDetectorStatus.Completed,
                normalizedMime,
                result.Extension,
                result.ExtensionMatchesMimeType);
            await UploadPipeline.ReportMimeDetectorAsync(
                progress,
                new UploadMimeDetectorProgress(
                    fileNumber,
                    detectorName,
                    UploadMimeDetectorStatus.Completed,
                    outcome.MimeType,
                    outcome.Extension,
                    outcome.ExtensionMatchesMimeType),
                token).ConfigureAwait(false);
            return result.Detectors is null
                ? result with { Detectors = [outcome] }
                : result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await UploadPipeline.ReportMimeDetectorAsync(
                progress,
                new UploadMimeDetectorProgress(
                    fileNumber,
                    detectorName,
                    UploadMimeDetectorStatus.Failed,
                    Error: ex.Message),
                CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }
}
