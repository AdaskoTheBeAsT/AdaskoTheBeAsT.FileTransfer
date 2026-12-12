using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using ContentDispositionHeaderValue = Microsoft.Net.Http.Headers.ContentDispositionHeaderValue;
using EntityTagHeaderValue = Microsoft.Net.Http.Headers.EntityTagHeaderValue;
using MediaTypeHeaderValue = Microsoft.Net.Http.Headers.MediaTypeHeaderValue;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

/// <summary>
/// Pure RFC 9110 HTTP header parsing, entity-tag comparison, and response header sanitization helpers
/// extracted from <see cref="HttpDownloadExecutor"/> (SRP).
/// </summary>
internal static class DownloadHttpHeaderHelper
{
    public static DownloadRange? ParseSingleByteRange(HttpRequest request)
    {
        if (!request.Headers.TryGetValue(HeaderNames.Range, out var rawValues) || rawValues.Count != 1)
        {
            return null;
        }

        var raw = rawValues[0];
        if (string.IsNullOrWhiteSpace(raw)
            || !System.Net.Http.Headers.RangeHeaderValue.TryParse(raw, out var parsed)
            || !string.Equals(parsed.Unit, "bytes", StringComparison.OrdinalIgnoreCase)
            || parsed.Ranges.Count != 1)
        {
            return null;
        }

        var item = parsed.Ranges.First();
        if (!item.From.HasValue)
        {
            // Suffix byte ranges (bytes=-N) are ignored in favor of a full 200 OK response.
            return null;
        }

        return new DownloadRange(item.From.Value, item.To);
    }

    public static string? ParseIfRangeEntityTag(HttpRequest request)
    {
        var typed = request.GetTypedHeaders().IfRange;
        return typed?.EntityTag?.ToString();
    }

    public static string? ParseIfMatch(HttpRequest request)
    {
        if (!request.Headers.TryGetValue(HeaderNames.IfMatch, out var values) || values.Count != 1)
        {
            return null;
        }

        var raw = values[0];
        if (string.IsNullOrWhiteSpace(raw) || raw.Contains('\r') || raw.Contains('\n'))
        {
            return null;
        }

        return raw.Trim();
    }

    public static EntityTagHeaderValue? FormatEntityTag(string? rawVersion)
    {
        if (string.IsNullOrWhiteSpace(rawVersion))
        {
            return null;
        }

        var trimmed = rawVersion.Trim();
        if (trimmed.Contains('\r') || trimmed.Contains('\n'))
        {
            return null;
        }

        if (EntityTagHeaderValue.TryParse(trimmed, out var parsed))
        {
            return parsed;
        }

        var sanitized = trimmed.Replace("\"", string.Empty, StringComparison.Ordinal);
        return sanitized.Length > 0 && EntityTagHeaderValue.TryParse($"\"{sanitized}\"", out var quoted)
            ? quoted
            : null;
    }

    public static bool MatchesIfNoneMatch(
        HttpRequest request,
        EntityTagHeaderValue current)
    {
        var headers = request.GetTypedHeaders().IfNoneMatch;
        if (headers is null || headers.Count == 0)
        {
            return false;
        }

        foreach (var candidate in headers)
        {
            if (candidate.Equals(EntityTagHeaderValue.Any) || candidate.Compare(current, useStrongComparison: false))
            {
                return true;
            }
        }

        return false;
    }

    public static string SanitizeContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType) || contentType.Contains('\r') || contentType.Contains('\n'))
        {
            return "application/octet-stream";
        }

        return MediaTypeHeaderValue.TryParse(contentType, out var parsed) && parsed.MediaType.HasValue
            ? parsed.MediaType.Value!
            : "application/octet-stream";
    }

    public static string BuildContentDisposition(
        string? fileName,
        bool inline)
    {
        var disposition = new ContentDispositionHeaderValue(inline ? "inline" : "attachment");
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            var sanitized = SanitizeFileName(fileName);
            if (sanitized.Length > 0)
            {
                disposition.SetHttpFileName(sanitized);
            }
        }

        return disposition.ToString();
    }

    private static string SanitizeFileName(string raw)
    {
        // Strip any directory portion and remove ASCII control characters / path separators.
        var lastSlash = raw.LastIndexOfAny(['/', '\\']);
        var leaf = lastSlash >= 0 ? raw[(lastSlash + 1)..] : raw;
        var builder = new StringBuilder(leaf.Length);
        foreach (var ch in leaf)
        {
            if (ch < 0x20 || ch == 0x7F || ch is '"' or '/' or '\\')
            {
                continue;
            }

            builder.Append(ch);
        }

        return builder.ToString().Trim();
    }
}
