using System.Buffers;
using System.IO.Compression;
using System.Xml;
using AdaskoTheBeAsT.FileTransfer.Internal;
using FileSignatures;
using FileSignatures.Formats;

namespace AdaskoTheBeAsT.FileTransfer.Detector.FileSignatures;

/// <summary>
/// Identifies MIME types from a bounded stream view using <see cref="FileFormatInspector"/>,
/// with stream-origin isolation, Office Open XML manifest bounds, and fail-closed handling for malformed containers.
/// </summary>
public sealed class FileSignaturesUploadMimeDetector : INamedUploadMimeDetector
{
    public const string DefaultDetectorName = "file-signatures";

    private const string ContentTypesEntryName = "[Content_Types].xml";
    private readonly int _inspectionBytes;
    private readonly int _maxOfficeOpenXmlManifestBytes;
    private readonly FileFormatInspector _inspector;
    private readonly FileFormatInspector? _nonOfficeOpenXmlInspector;

    public FileSignaturesUploadMimeDetector()
        : this(new FileSignaturesUploadMimeDetectorOptions())
    {
    }

    public FileSignaturesUploadMimeDetector(FileSignaturesUploadMimeDetectorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.InspectionBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            options.InspectionBytes,
            FileSignaturesUploadMimeDetectorOptions.MaximumInspectionBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxOfficeOpenXmlManifestBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            options.MaxOfficeOpenXmlManifestBytes,
            FileSignaturesUploadMimeDetectorOptions.MaximumOfficeOpenXmlManifestBytes);

        _inspectionBytes = options.InspectionBytes;
        _maxOfficeOpenXmlManifestBytes = options.MaxOfficeOpenXmlManifestBytes;

        FileFormat[] formats;
        if (options.Formats is null)
        {
            formats = [.. FileFormatLocator.GetFormats()];
        }
        else
        {
            formats = [.. options.Formats];
            if (formats.Length == 0)
            {
                throw new ArgumentException("Configure at least one file format.", nameof(options));
            }

            if (Array.Exists(formats, static format => format is null))
            {
                throw new ArgumentException("Configured file formats cannot contain null entries.", nameof(options));
            }
        }

        _inspector = new FileFormatInspector(formats);
        if (Array.Exists(formats, static format => format is OfficeOpenXml))
        {
            _nonOfficeOpenXmlInspector = new FileFormatInspector(
                Array.FindAll(formats, static format => format is not OfficeOpenXml));
        }
    }

    /// <inheritdoc />
    public string DetectorName => DefaultDetectorName;

    /// <inheritdoc />
    public async ValueTask<string?> DetectAsync(
        Stream source,
        CancellationToken cancellationToken)
    {
        var format = await DetectFormatAsync(source, cancellationToken).ConfigureAwait(false);
        return format?.MediaType;
    }

    /// <inheritdoc />
    public async ValueTask<UploadMimeDetectionResult> DetectResultAsync(
        Stream source,
        string? fileName = null,
        CancellationToken cancellationToken = default)
    {
        var format = await DetectFormatAsync(source, cancellationToken).ConfigureAwait(false);
        return CreateResult(format, fileName);
    }

    /// <summary>Identifies the MIME type from the first <paramref name="count"/> bytes of an existing buffer,
    /// up to the configured inspection limit.</summary>
    public string? Detect(
        byte[] buffer,
        int count) =>
        DetectFormat(buffer, count)?.MediaType;

    /// <summary>Identifies the MIME type, canonical extension, and file-name extension match from the first
    /// <paramref name="count"/> bytes of an existing buffer, up to the configured inspection limit.</summary>
    public UploadMimeDetectionResult DetectResult(
        byte[] buffer,
        int count,
        string? fileName = null) =>
        CreateResult(DetectFormat(buffer, count), fileName);

    private async ValueTask<FileFormat?> DetectFormatAsync(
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
                var detected = DetectFormatSeekable(source, origin, remaining);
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
            return DetectFormatSeekable(memory, 0, read);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private FileFormat? DetectFormat(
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
        return DetectFormatSeekable(memory, 0, count);
    }

    private static UploadMimeDetectionResult CreateResult(
        FileFormat? format,
        string? fileName)
    {
        if (format is null)
        {
            return UploadMimeExtensionMap.CreateResult(null, fileName);
        }

        return UploadMimeExtensionMap.CreateResult(
            format.MediaType,
            fileName,
            preferredExtension: format.Extension);
    }

    private FileFormat? DetectFormatSeekable(
        Stream source,
        long origin,
        long length)
    {
        var inspector = _inspector;
        if (_nonOfficeOpenXmlInspector is not null
            && HasZipHeader(source, origin, length)
            && !IsOfficeOpenXmlManifestSafe(source, origin, length))
        {
            inspector = _nonOfficeOpenXmlInspector;
        }

        using var view = new BoundedSeekableSubStream(source, origin, length, _inspectionBytes);
        try
        {
            return inspector.DetermineFileFormat(view);
        }
        catch (Exception ex) when (IsMalformedFormatException(ex))
        {
            return null;
        }
    }

    private static bool HasZipHeader(
        Stream source,
        long origin,
        long length)
    {
        if (length < 4)
        {
            return false;
        }

        source.Seek(origin, SeekOrigin.Begin);
        Span<byte> prefix = stackalloc byte[4];
        var read = 0;
        while (read < prefix.Length)
        {
            var chunk = source.Read(prefix[read..]);
            if (chunk <= 0)
            {
                return false;
            }

            read += chunk;
        }

        return prefix is [0x50, 0x4B, 0x03, 0x04] or [0x50, 0x4B, 0x05, 0x06] or [0x50, 0x4B, 0x07, 0x08];
    }

    private bool IsOfficeOpenXmlManifestSafe(
        Stream source,
        long origin,
        long length)
    {
        try
        {
            using var view = new BoundedSeekableSubStream(source, origin, length, _inspectionBytes);
            using var archive = new ZipArchive(view, ZipArchiveMode.Read, leaveOpen: true);
            ZipArchiveEntry? contentTypesEntry = null;
            foreach (var entry in archive.Entries)
            {
                var normalizedName = entry.FullName.TrimStart('/', '\\');
                if (!string.Equals(normalizedName, ContentTypesEntryName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (contentTypesEntry is not null)
                {
                    return false;
                }

                contentTypesEntry = entry;
            }

            if (contentTypesEntry is null)
            {
                return true;
            }

            if (contentTypesEntry.Length < 0 || contentTypesEntry.Length > _maxOfficeOpenXmlManifestBytes)
            {
                return false;
            }

            var probeLimit = _maxOfficeOpenXmlManifestBytes + 1;
            var manifestBuffer = ArrayPool<byte>.Shared.Rent(probeLimit);
            try
            {
                int totalRead;
                using (var entryStream = contentTypesEntry.Open())
                {
                    totalRead = ReadUpTo(entryStream, manifestBuffer, probeLimit);
                }

                if (totalRead > _maxOfficeOpenXmlManifestBytes)
                {
                    return false;
                }

                using var manifestStream = new MemoryStream(manifestBuffer, 0, totalRead, writable: false);
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = _maxOfficeOpenXmlManifestBytes,
                };
                using var reader = XmlReader.Create(manifestStream, settings);
                while (reader.Read())
                {
                    // Drain the manifest XML stream to enforce DTD prohibition, well-formedness, and character limits.
                }

                return true;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(manifestBuffer, clearArray: true);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or XmlException
                                       or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    private static int ReadUpTo(
        Stream stream,
        byte[] buffer,
        int count)
    {
        var total = 0;
        while (total < count)
        {
            var read = stream.Read(buffer, total, count - total);
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private static bool IsMalformedFormatException(Exception ex) =>
        ex is InvalidDataException
            or EndOfStreamException
            or XmlException
            or NotSupportedException
            or ArgumentOutOfRangeException
        || string.Equals(ex.GetType().Namespace, "OpenMcdf", StringComparison.Ordinal);
}
