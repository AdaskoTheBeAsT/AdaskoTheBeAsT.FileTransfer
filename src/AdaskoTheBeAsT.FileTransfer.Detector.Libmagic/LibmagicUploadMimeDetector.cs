using System.Buffers;
using HeyRed.Mime;

namespace AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;

/// <summary>Identifies MIME types from a bounded sample using libmagic.</summary>
public sealed class LibmagicUploadMimeDetector : INamedUploadMimeDetector
{
    public const string DefaultDetectorName = "libmagic";

    private const MagicOpenFlags MimeFlags = MagicOpenFlags.MAGIC_ERROR
                                             | MagicOpenFlags.MAGIC_MIME_TYPE
                                             | MagicOpenFlags.MAGIC_NO_CHECK_COMPRESS
                                             | MagicOpenFlags.MAGIC_NO_CHECK_ELF
                                             | MagicOpenFlags.MAGIC_NO_CHECK_APPTYPE;

    private readonly int _inspectionBytes;

    public LibmagicUploadMimeDetector(LibmagicUploadMimeDetectorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.InspectionBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            options.InspectionBytes,
            LibmagicUploadMimeDetectorOptions.MaximumInspectionBytes);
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
        var bytes = ArrayPool<byte>.Shared.Rent(_inspectionBytes);
        try
        {
            var read = await source.ReadAtLeastAsync(
                    bytes.AsMemory(0, _inspectionBytes),
                    _inspectionBytes,
                    false,
                    cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return read == 0 ? null : Detect(bytes, read);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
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
    public string Detect(
        byte[] buffer,
        int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, buffer.Length);
        using var magic = new Magic(MimeFlags, MimeGuesser.MagicFilePath);
        return count == 0 ? magic.Read([], 0) : magic.Read(buffer, Math.Min(count, _inspectionBytes));
    }

    /// <summary>Identifies the MIME type, canonical extension, and file-name extension match from the first
    /// <paramref name="count"/> bytes of an existing buffer, up to the configured inspection limit.</summary>
    public UploadMimeDetectionResult DetectResult(
        byte[] buffer,
        int count,
        string? fileName = null)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, buffer.Length);
        if (count == 0)
        {
            return UploadMimeExtensionMap.CreateResult(null, fileName);
        }

        return CreateResult(Detect(buffer, count), fileName);
    }

    private static UploadMimeDetectionResult CreateResult(
        string? mimeType,
        string? fileName)
    {
        if (string.IsNullOrWhiteSpace(mimeType))
        {
            return UploadMimeExtensionMap.CreateResult(null, fileName);
        }

        var trimmed = mimeType.Trim();
        string? fallbackExtension = null;
        if (UploadMimeExtensionMap.TryGetCanonicalExtension(trimmed) is null)
        {
            var mapped = MimeTypesMap.GetExtension(trimmed);
            if (!string.IsNullOrWhiteSpace(mapped)
                && !IsFallbackPlaceholder(trimmed, mapped))
            {
                fallbackExtension = mapped;
            }
        }

        return UploadMimeExtensionMap.CreateResult(trimmed, fileName, preferredExtension: fallbackExtension);
    }

    private static bool IsFallbackPlaceholder(
        string mimeType,
        string extension) =>
        (string.Equals(extension, "bin", StringComparison.OrdinalIgnoreCase)
         && !string.Equals(mimeType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
        || (string.Equals(extension, "ez", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(mimeType, "application/andrew-inset", StringComparison.OrdinalIgnoreCase));
}
