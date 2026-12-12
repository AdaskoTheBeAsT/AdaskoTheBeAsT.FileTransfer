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
        var pairs = headerValue.Split(',');
        foreach (var rawPair in pairs)
        {
            var trimmed = rawPair.Trim();
            if (trimmed.Length == 0)
            {
                fields = [];
                return false;
            }

            var spaceIndex = trimmed.IndexOf(' ', StringComparison.Ordinal);
            string key;
            string value;
            if (spaceIndex < 0)
            {
                key = trimmed;
                value = string.Empty;
            }
            else
            {
                key = trimmed[..spaceIndex];
                var base64 = trimmed[(spaceIndex + 1)..].Trim();
                if (base64.Length == 0 || base64.IndexOf(' ', StringComparison.Ordinal) >= 0)
                {
                    fields = [];
                    return false;
                }

                byte[] decoded;
                try
                {
                    decoded = Convert.FromBase64String(base64);
                }
                catch (FormatException)
                {
                    fields = [];
                    return false;
                }

                if (decoded.Length > maxFieldBytes)
                {
                    fields = [];
                    return false;
                }

                try
                {
                    value = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                        .GetString(decoded);
                }
                catch (DecoderFallbackException)
                {
                    fields = [];
                    return false;
                }
            }

            if (!IsValidMetadataKey(key) || !seenKeys.Add(key))
            {
                fields = [];
                return false;
            }

            if (key.Equals("filename", StringComparison.OrdinalIgnoreCase))
            {
                if (value.Length > 0)
                {
                    fileName = value;
                }
            }
            else if (key.Equals("fieldName", StringComparison.OrdinalIgnoreCase))
            {
                if (value.Length > 0)
                {
                    fieldName = value;
                }
            }
            else
            {
                if (extraFields.Count >= maxFields)
                {
                    fields = [];
                    return false;
                }

                extraFields.Add(new UploadField(key, value));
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

    private static bool IsValidMetadataKey(string key)
    {
        if (key.Length == 0 || key.Length > 128)
        {
            return false;
        }

        foreach (var ch in key)
        {
            if (ch <= 0x20 || ch >= 0x7F || ch == ',')
            {
                return false;
            }
        }

        return true;
    }
}
