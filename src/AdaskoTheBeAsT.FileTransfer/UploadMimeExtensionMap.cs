using System.Collections.Frozen;

namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>
/// Maps canonical file extensions and valid extension aliases to MIME media types,
/// and evaluates whether a file name's extension matches a detected MIME type.
/// </summary>
public static class UploadMimeExtensionMap
{
    private static readonly FrozenDictionary<string, string[]> MimeToExtensions =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["application/epub+zip"] = [".epub"],
            ["application/gzip"] = [".gz", ".gzip"],
            ["application/java-archive"] = [".jar"],
            ["application/javascript"] = [".js", ".mjs", ".cjs"],
            ["application/json"] = [".json"],
            ["application/ld+json"] = [".jsonld"],
            ["application/msword"] = [".doc", ".dot"],
            ["application/octet-stream"] = [".bin"],
            ["application/ogg"] = [".ogx"],
            ["application/pdf"] = [".pdf"],
            ["application/postscript"] = [".ps", ".eps", ".ai"],
            ["application/rtf"] = [".rtf"],
            ["application/vnd.amazon.ebook"] = [".azw"],
            ["application/vnd.apple.installer+xml"] = [".mpkg"],
            ["application/vnd.ms-cab-compressed"] = [".cab"],
            ["application/vnd.ms-excel"] = [".xls", ".xlt", ".xla"],
            ["application/vnd.ms-excel.sheet.binary.macroenabled.12"] = [".xlsb"],
            ["application/vnd.ms-excel.sheet.macroenabled.12"] = [".xlsm"],
            ["application/vnd.ms-fontobject"] = [".eot"],
            ["application/vnd.ms-htmlhelp"] = [".chm"],
            ["application/vnd.ms-outlook"] = [".msg"],
            ["application/vnd.ms-powerpoint"] = [".ppt", ".pot", ".pps"],
            ["application/vnd.ms-powerpoint.presentation.macroenabled.12"] = [".pptm"],
            ["application/vnd.ms-word.document.macroenabled.12"] = [".docm"],
            ["application/vnd.oasis.opendocument.presentation"] = [".odp"],
            ["application/vnd.oasis.opendocument.spreadsheet"] = [".ods"],
            ["application/vnd.oasis.opendocument.text"] = [".odt"],
            ["application/vnd.openxmlformats-officedocument.presentationml.presentation"] = [".pptx"],
            ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] = [".xlsx"],
            ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"] = [".docx"],
            ["application/vnd.rar"] = [".rar"],
            ["application/vnd.visio"] = [".vsd", ".vsdx"],
            ["application/wasm"] = [".wasm"],
            ["application/x-7z-compressed"] = [".7z"],
            ["application/x-bzip"] = [".bz"],
            ["application/x-bzip2"] = [".bz2"],
            ["application/x-cdf"] = [".cda"],
            ["application/x-csh"] = [".csh"],
            ["application/x-dosexec"] = [".exe", ".dll", ".com", ".sys"],
            ["application/x-executable"] = [".bin", ".elf"],
            ["application/x-freearc"] = [".arc"],
            ["application/x-gzip"] = [".gz", ".gzip"],
            ["application/x-httpd-php"] = [".php"],
            ["application/x-msdownload"] = [".exe", ".dll", ".msi"],
            ["application/x-rar-compressed"] = [".rar"],
            ["application/x-sh"] = [".sh"],
            ["application/x-sqlite3"] = [".sqlite", ".sqlite3", ".db"],
            ["application/x-tar"] = [".tar"],
            ["application/x-xz"] = [".xz"],
            ["application/x-zip-compressed"] = [".zip"],
            ["application/xhtml+xml"] = [".xhtml", ".xht"],
            ["application/xml"] = [".xml", ".xsd", ".xsl"],
            ["application/yaml"] = [".yaml", ".yml"],
            ["application/zip"] = [".zip"],
            ["application/zstd"] = [".zst"],
            ["audio/aac"] = [".aac"],
            ["audio/aiff"] = [".aiff", ".aif", ".aifc"],
            ["audio/amr"] = [".amr"],
            ["audio/flac"] = [".flac"],
            ["audio/midi"] = [".mid", ".midi"],
            ["audio/mp4"] = [".m4a", ".mp4a"],
            ["audio/mpeg"] = [".mp3", ".mpga", ".mp2"],
            ["audio/ogg"] = [".oga", ".ogg", ".opus"],
            ["audio/opus"] = [".opus"],
            ["audio/wav"] = [".wav"],
            ["audio/webm"] = [".weba"],
            ["audio/x-aiff"] = [".aiff", ".aif", ".aifc"],
            ["audio/x-flac"] = [".flac"],
            ["audio/x-m4a"] = [".m4a"],
            ["audio/x-midi"] = [".mid", ".midi"],
            ["audio/x-wav"] = [".wav"],
            ["font/otf"] = [".otf"],
            ["font/ttf"] = [".ttf"],
            ["font/woff"] = [".woff"],
            ["font/woff2"] = [".woff2"],
            ["image/apng"] = [".apng"],
            ["image/avif"] = [".avif"],
            ["image/bmp"] = [".bmp"],
            ["image/gif"] = [".gif"],
            ["image/heic"] = [".heic"],
            ["image/heif"] = [".heif"],
            ["image/jpeg"] = [".jpg", ".jpeg", ".jpe", ".jfif"],
            ["image/jxl"] = [".jxl"],
            ["image/png"] = [".png"],
            ["image/svg+xml"] = [".svg", ".svgz"],
            ["image/tiff"] = [".tif", ".tiff"],
            ["image/vnd.adobe.photoshop"] = [".psd"],
            ["image/vnd.dwg"] = [".dwg"],
            ["image/vnd.microsoft.icon"] = [".ico"],
            ["image/webp"] = [".webp"],
            ["image/x-icon"] = [".ico"],
            ["image/x-ms-bmp"] = [".bmp"],
            ["message/rfc822"] = [".eml", ".mime"],
            ["text/calendar"] = [".ics", ".ifb"],
            ["text/css"] = [".css"],
            ["text/csv"] = [".csv"],
            ["text/html"] = [".html", ".htm"],
            ["text/javascript"] = [".js", ".mjs", ".cjs"],
            ["text/markdown"] = [".md", ".markdown"],
            ["text/plain"] = [".txt", ".text", ".log", ".ini", ".conf", ".cfg", ".def", ".list", ".in"],
            ["text/rtf"] = [".rtf"],
            ["text/tab-separated-values"] = [".tsv"],
            ["text/vcard"] = [".vcf", ".vcard"],
            ["text/xml"] = [".xml", ".xsd", ".xsl"],
            ["text/yaml"] = [".yaml", ".yml"],
            ["video/3gpp"] = [".3gp"],
            ["video/3gpp2"] = [".3g2"],
            ["video/mp2t"] = [".ts"],
            ["video/mp4"] = [".mp4", ".m4v"],
            ["video/mpeg"] = [".mpeg", ".mpg", ".mpe"],
            ["video/ogg"] = [".ogv"],
            ["video/quicktime"] = [".mov", ".qt"],
            ["video/webm"] = [".webm"],
            ["video/x-flv"] = [".flv"],
            ["video/x-matroska"] = [".mkv"],
            ["video/x-ms-wmv"] = [".wmv"],
            ["video/x-msvideo"] = [".avi"],
            ["application/vnd.microsoft.portable-executable"] = [".exe", ".dll", ".sys"],
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>Normalizes a file extension to lowercase invariant with a leading dot (for example, <c>.png</c>).</summary>
    public static string? NormalizeExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return null;
        }

        var span = extension.AsSpan().Trim();
        if (span.Length == 0)
        {
            return null;
        }

        if (span[0] == '.')
        {
            span = span[1..];
        }

        if (span.Length == 0 || !IsSafeExtensionBody(span))
        {
            return null;
        }

        return "." + span.ToString().ToLowerInvariant();
    }

    /// <summary>
    /// Safely extracts the lowercase extension (with leading dot) from an untrusted file name,
    /// returning <see langword="null"/> when absent, a dotfile, or containing unsafe characters.
    /// </summary>
    public static string? ExtractExtension(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var span = fileName.AsSpan();
        var lastSeparator = span.LastIndexOfAny('/', '\\');
        var segment = lastSeparator >= 0 ? span[(lastSeparator + 1)..] : span;
        var lastDot = segment.LastIndexOf('.');
        if (lastDot <= 0 || lastDot == segment.Length - 1)
        {
            return null;
        }

        var body = segment[(lastDot + 1)..];
        if (!IsSafeExtensionBody(body))
        {
            return null;
        }

        return "." + body.ToString().ToLowerInvariant();
    }

    /// <summary>Returns the canonical extension (with leading dot) for <paramref name="mimeType"/>, or <see langword="null"/> if unknown.</summary>
    public static string? TryGetCanonicalExtension(string? mimeType)
    {
        if (string.IsNullOrWhiteSpace(mimeType))
        {
            return null;
        }

        return MimeToExtensions.TryGetValue(mimeType.Trim(), out var extensions) && extensions.Length > 0
            ? extensions[0]
            : null;
    }

    /// <summary>Returns all known extensions (with leading dot) for <paramref name="mimeType"/>.</summary>
    public static IReadOnlyList<string> GetKnownExtensions(string? mimeType)
    {
        if (string.IsNullOrWhiteSpace(mimeType))
        {
            return [];
        }

        return MimeToExtensions.TryGetValue(mimeType.Trim(), out var extensions)
            ? extensions
            : [];
    }

    /// <summary>Checks whether <paramref name="extension"/> is a recognized extension for <paramref name="mimeType"/>.</summary>
    public static bool IsExtensionMatch(
        string? mimeType,
        string? extension,
        IEnumerable<string>? additionalKnownExtensions = null)
    {
        if (string.IsNullOrWhiteSpace(mimeType))
        {
            return false;
        }

        var normalized = NormalizeExtension(extension);
        if (normalized is null)
        {
            return false;
        }

        if (MimeToExtensions.TryGetValue(mimeType.Trim(), out var known))
        {
            for (var i = 0; i < known.Length; i++)
            {
                if (string.Equals(known[i], normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        if (additionalKnownExtensions is not null)
        {
            foreach (var candidate in additionalKnownExtensions)
            {
                if (string.Equals(NormalizeExtension(candidate), normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Creates an <see cref="UploadMimeDetectionResult"/> combining MIME type, canonical extension, and file-name extension match.</summary>
    public static UploadMimeDetectionResult CreateResult(
        string? mimeType,
        string? fileName = null,
        string? preferredExtension = null,
        IEnumerable<string>? additionalKnownExtensions = null)
    {
        var hasFileName = !string.IsNullOrWhiteSpace(fileName);
        if (string.IsNullOrWhiteSpace(mimeType))
        {
            return new UploadMimeDetectionResult(null, null, hasFileName ? false : null);
        }

        var trimmedMime = mimeType.Trim();
        var canonicalExtension = NormalizeExtension(preferredExtension)
                                 ?? TryGetCanonicalExtension(trimmedMime)
                                 ?? FirstNormalizedExtension(additionalKnownExtensions);

        if (!hasFileName)
        {
            return new UploadMimeDetectionResult(trimmedMime, canonicalExtension, null);
        }

        var fileExtension = ExtractExtension(fileName);
        if (fileExtension is null)
        {
            return new UploadMimeDetectionResult(trimmedMime, canonicalExtension, false);
        }

        var matches = string.Equals(canonicalExtension, fileExtension, StringComparison.OrdinalIgnoreCase)
                      || IsExtensionMatch(trimmedMime, fileExtension, additionalKnownExtensions);

        return new UploadMimeDetectionResult(trimmedMime, canonicalExtension, matches);
    }

    private static string? FirstNormalizedExtension(IEnumerable<string>? extensions)
    {
        if (extensions is null)
        {
            return null;
        }

        foreach (var candidate in extensions)
        {
            if (NormalizeExtension(candidate) is { } normalized)
            {
                return normalized;
            }
        }

        return null;
    }

    private static bool IsSafeExtensionBody(ReadOnlySpan<char> span)
    {
        for (var i = 0; i < span.Length; i++)
        {
            var ch = span[i];
            if (!char.IsAsciiLetterOrDigit(ch))
            {
                return false;
            }
        }

        return true;
    }
}
