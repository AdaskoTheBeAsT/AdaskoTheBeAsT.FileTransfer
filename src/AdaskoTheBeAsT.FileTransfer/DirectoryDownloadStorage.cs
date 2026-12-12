using System.Globalization;
using AdaskoTheBeAsT.FileTransfer.Internal;

namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Streams previously stored files out of a private, application-owned directory with byte-range and ETag support.</summary>
public sealed class DirectoryDownloadStorage(string directory) : IDownloadStorage
{
    private readonly string _directory = Path.GetFullPath(directory);

    /// <inheritdoc />
    public Task<DownloadResult> OpenReadAsync(
        DownloadRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        var path = GetPath(request.Id);

        FileStream stream;
        try
        {
            stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new DownloadFailedException(DownloadError.NotFound, "The requested file was not found.", ex);
        }

        try
        {
            var totalLength = stream.Length;
            var lastModified = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
            var version = string.Create(
                CultureInfo.InvariantCulture,
                $"\"{totalLength:x}-{lastModified.UtcTicks:x}\"");

            if (!string.IsNullOrWhiteSpace(request.IfMatch) && request.IfMatch.Trim() != "*"
                                                            && !MatchesTag(version, request.IfMatch))
            {
                throw new DownloadFailedException(
                    DownloadError.PreconditionFailed,
                    "The file ETag did not match the supplied If-Match precondition.");
            }

            if (request.Range is { } range)
            {
                var contentRange = ProviderDownload.ResolveRange(totalLength, range);
                stream.Position = contentRange.From;
                Stream bounded = new BoundedReadStream(stream, contentRange.Length, leaveOpen: false);
                return Task.FromResult(
                    new DownloadResult(
                        bounded,
                        length: contentRange.Length,
                        version: version,
                        lastModified: lastModified,
                        contentRange: contentRange,
                        supportsRange: true));
            }

            return Task.FromResult(
                new DownloadResult(
                    stream,
                    length: totalLength,
                    version: version,
                    lastModified: lastModified,
                    supportsRange: true));
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static bool MatchesTag(
        string actual,
        string expected) =>
        string.Equals(
            actual.Trim().Trim('"'),
            expected.Trim().TrimStart('W', '/').Trim('"'),
            StringComparison.Ordinal);

    private string GetPath(string key)
    {
        if (!Guid.TryParseExact(key, "N", out var parsed) || parsed.ToString("N") != key)
        {
            throw new ArgumentException("Expected a server-generated upload key.", nameof(key));
        }

        return Path.Combine(_directory, key);
    }
}
