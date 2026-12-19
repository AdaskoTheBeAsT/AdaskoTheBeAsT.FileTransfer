using System.Buffers;
using System.Xml;
using AdaskoTheBeAsT.FileTransfer.Internal;
using ManagedCode.MimeTypes;

namespace AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes;

/// <summary>
/// Identifies MIME types from a bounded stream view using <see cref="MimeHelper.TryGetMimeTypeByContent(Stream, out string)"/>,
/// with stream-origin isolation and fail-closed handling when content cannot be identified.
/// </summary>
public sealed class ManagedCodeMimeTypesUploadMimeDetector : INamedUploadMimeDetector
{
    public const string DefaultDetectorName = "managedcode-mimetypes";

    private readonly int _inspectionBytes;

    public ManagedCodeMimeTypesUploadMimeDetector()
        : this(new ManagedCodeMimeTypesUploadMimeDetectorOptions())
    {
    }

    public ManagedCodeMimeTypesUploadMimeDetector(ManagedCodeMimeTypesUploadMimeDetectorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.InspectionBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            options.InspectionBytes,
            ManagedCodeMimeTypesUploadMimeDetectorOptions.MaximumInspectionBytes);
        _inspectionBytes = options.InspectionBytes;
    }

    /// <inheritdoc />
    public string DetectorName => DefaultDetectorName;

    /// <inheritdoc />
    public async ValueTask<string?> DetectAsync(
        Stream source,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();

        if (source.CanSeek)
        {
            var origin = source.Position;
            var remaining = source.Length - origin;
            if (remaining <= 0)
            {
                return null;
            }

            try
            {
                var detected = DetectSeekable(source, origin, remaining);
                cancellationToken.ThrowIfCancellationRequested();
                return detected;
            }
            finally
            {
                source.Position = origin;
            }
        }

        var buffer = ArrayPool<byte>.Shared.Rent(_inspectionBytes);
        try
        {
            var read = await source.ReadAtLeastAsync(
                    buffer.AsMemory(0, _inspectionBytes),
                    _inspectionBytes,
                    false,
                    cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (read == 0)
            {
                return null;
            }

            using var memory = new MemoryStream(buffer, 0, read, writable: false);
            return DetectSeekable(memory, 0, read);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    /// <inheritdoc />
    public async ValueTask<UploadMimeDetectionResult> DetectResultAsync(
        Stream source,
        string? fileName = null,
        CancellationToken cancellationToken = default)
    {
        var mimeType = await DetectAsync(source, cancellationToken).ConfigureAwait(false);
        return CreateResult(mimeType, fileName);
    }

    /// <summary>Identifies the MIME type from the first <paramref name="count"/> bytes of an existing buffer,
    /// up to the configured inspection limit.</summary>
    public string? Detect(
        byte[] buffer,
        int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, buffer.Length);
        if (count == 0)
        {
            return null;
        }

        using var memory = new MemoryStream(buffer, 0, count, writable: false);
        return DetectSeekable(memory, 0, count);
    }

    /// <summary>Identifies the MIME type, canonical extension, and file-name extension match from the first
    /// <paramref name="count"/> bytes of an existing buffer, up to the configured inspection limit.</summary>
    public UploadMimeDetectionResult DetectResult(
        byte[] buffer,
        int count,
        string? fileName = null) =>
        CreateResult(Detect(buffer, count), fileName);

    private static UploadMimeDetectionResult CreateResult(
        string? mimeType,
        string? fileName)
    {
        if (string.IsNullOrWhiteSpace(mimeType))
        {
            return UploadMimeExtensionMap.CreateResult(null, fileName);
        }

        var trimmed = mimeType.Trim();
        IReadOnlyCollection<string>? knownExtensions = MimeHelper.TryGetExtensions(trimmed, out var extensions)
            ? extensions
            : null;
        return UploadMimeExtensionMap.CreateResult(
            trimmed,
            fileName,
            preferredExtension: null,
            additionalKnownExtensions: knownExtensions);
    }

    private string? DetectSeekable(
        Stream source,
        long origin,
        long length)
    {
        using var view = new BoundedSeekableSubStream(source, origin, length, _inspectionBytes);
        try
        {
            return MimeHelper.TryGetMimeTypeByContent(view, out var mimeType)
                   && !string.IsNullOrWhiteSpace(mimeType)
                ? mimeType
                : null;
        }
        catch (Exception ex) when (IsMalformedFormatException(ex))
        {
            return null;
        }
    }

    private static bool IsMalformedFormatException(Exception ex) =>
        ex is InvalidDataException
            or EndOfStreamException
            or XmlException
            or NotSupportedException
            or ArgumentOutOfRangeException;
}
