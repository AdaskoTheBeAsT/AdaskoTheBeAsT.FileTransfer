using System.Text;

namespace AdaskoTheBeAsT.FileTransfer.Source.Tus;

/// <summary>Constants and header parsers for the Tus 1.0.0 resumable upload protocol.</summary>
public static class TusProtocol
{
    public const string Version = "1.0.0";
    public const string SupportedExtensions = "creation,creation-with-upload,termination,expiration,checksum";
    public const string SupportedChecksumAlgorithms = "sha256";
    public const string PatchContentType = "application/offset+octet-stream";

    public const string ResumableHeader = "Tus-Resumable";
    public const string VersionHeader = "Tus-Version";
    public const string ExtensionHeader = "Tus-Extension";
    public const string MaxSizeHeader = "Tus-Max-Size";
    public const string ChecksumAlgorithmHeader = "Tus-Checksum-Algorithm";
    public const string UploadLengthHeader = "Upload-Length";
    public const string UploadOffsetHeader = "Upload-Offset";
    public const string UploadMetadataHeader = "Upload-Metadata";
    public const string UploadExpiresHeader = "Upload-Expires";
    public const string UploadChecksumHeader = "Upload-Checksum";
    public const string StorageIdHeader = "X-Upload-Storage-Id";
    public const string MimeTypeHeader = "X-Upload-Mime-Type";

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    internal static bool TryParseMetadata(
        string? headerValue,
        int maxFields,
        int maxFieldBytes,
        out string fileName,
        out string fieldName,
        out IReadOnlyList<UploadField> fields)
    {
        fileName = "upload.bin";
        fieldName = "file";
        if (string.IsNullOrWhiteSpace(headerValue))
        {
            fields = [];
            return true;
        }

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var extraFields = new List<UploadField>();
        foreach (var rawPair in headerValue.Split(','))
        {
            if (!TryParseMetadataPair(rawPair, maxFieldBytes, out var key, out var value)
                || !seenKeys.Add(key)
                || !TryApplyMetadataEntry(key, value, maxFields, ref fileName, ref fieldName, extraFields))
            {
                fields = [];
                return false;
            }
        }

        fields = extraFields.AsReadOnly();
        return true;
    }

    internal static bool TryParseChecksum(
        string headerValue,
        out TusChecksum? checksum)
    {
        checksum = null;
        if (string.IsNullOrWhiteSpace(headerValue))
        {
            return false;
        }

        var parts = headerValue.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
        {
            return false;
        }

        var algorithm = parts[0].Trim().ToLowerInvariant();
        if (!string.Equals(algorithm, "sha256", StringComparison.Ordinal))
        {
            return false;
        }

        byte[] expectedHash;
        try
        {
            expectedHash = Convert.FromBase64String(parts[1].Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        if (expectedHash.Length != 32)
        {
            return false;
        }

        checksum = new TusChecksum(algorithm, expectedHash);
        return true;
    }

    private static bool TryParseMetadataPair(
        string rawPair,
        int maxFieldBytes,
        out string key,
        out string value)
    {
        key = string.Empty;
        value = string.Empty;
        var trimmed = rawPair.Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        var spaceIndex = trimmed.IndexOf(' ', StringComparison.Ordinal);
        if (spaceIndex < 0)
        {
            key = trimmed;
            return IsValidMetadataKey(key);
        }

        key = trimmed[..spaceIndex];
        var base64 = trimmed[(spaceIndex + 1)..].Trim();
        return IsValidMetadataKey(key) && TryDecodeMetadataValue(base64, maxFieldBytes, out value);
    }

    private static bool TryDecodeMetadataValue(
        string base64,
        int maxFieldBytes,
        out string value)
    {
        value = string.Empty;
        if (base64.Length == 0 || base64.Contains(' ', StringComparison.Ordinal))
        {
            return false;
        }

        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return false;
        }

        if (decoded.Length > maxFieldBytes)
        {
            return false;
        }

        try
        {
            value = StrictUtf8.GetString(decoded);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static bool TryApplyMetadataEntry(
        string key,
        string value,
        int maxFields,
        ref string fileName,
        ref string fieldName,
        List<UploadField> extraFields)
    {
        if (key.Equals("filename", StringComparison.OrdinalIgnoreCase))
        {
            if (value.Length > 0)
            {
                fileName = value;
            }

            return true;
        }

        if (key.Equals("fieldName", StringComparison.OrdinalIgnoreCase))
        {
            if (value.Length > 0)
            {
                fieldName = value;
            }

            return true;
        }

        if (extraFields.Count >= maxFields)
        {
            return false;
        }

        extraFields.Add(new UploadField(key, value));
        return true;
    }

    private static bool IsValidMetadataKey(string key) =>
        key.Length is > 0 and <= 128
        && key.All(static ch => ch > 0x20 && ch < 0x7F && ch != ',');
}
