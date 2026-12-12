using Microsoft.AspNetCore.Http;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

/// <summary>Execution parameters for streaming a single file download through <see cref="IHttpDownloadExecutor"/>.</summary>
public sealed class DownloadExecutionOptions
{
    /// <summary>The registered name of the <see cref="IDownloadStorage"/> (or <see cref="IUploadStorage"/>) target.</summary>
    public required string TargetName { get; init; }

    /// <summary>The storage identifier returned in <see cref="StorageReceipt.Id"/>.</summary>
    public required string Id { get; init; }

    /// <summary>Optional display filename emitted in <c>Content-Disposition</c> after header sanitization.</summary>
    public string? FileName { get; init; }

    /// <summary>Optional verified MIME type override. Falls back to storage metadata, then <c>application/octet-stream</c>.</summary>
    public string? ContentType { get; init; }

    /// <summary>
    /// When <c>false</c> (the default), emits <c>Content-Disposition: attachment</c> so browsers do not execute untrusted
    /// uploads inline. Set to <c>true</c> only for vetted, safe content types.
    /// </summary>
    public bool Inline { get; init; }

    /// <summary>Cache-Control header value emitted on responses. Defaults to <c>private, no-store</c>.</summary>
    public string? CacheControl { get; init; } = "private, no-store";

    /// <summary>Enables RFC 9110 single byte-range requests (<c>206 Partial Content</c>). Defaults to <c>true</c>.</summary>
    public bool EnableRangeProcessing { get; init; } = true;

    /// <summary>Optional server-enforced storage version/ETag precondition.</summary>
    public string? IfMatch { get; init; }
}

/// <summary>Outcome of an application-provided download authorization and metadata resolution callback.</summary>
public enum DownloadResolutionKind
{
    Allow,
    NotFound,
    Forbid,
}

/// <summary>Describes whether a download request is authorized and which stored object and headers to serve.</summary>
public sealed record DownloadResolution
{
    private DownloadResolution(
        DownloadResolutionKind kind,
        string? id = null,
        string? fileName = null,
        string? contentType = null,
        bool inline = false,
        string? ifMatch = null,
        string? cacheControl = null,
        string? targetName = null)
    {
        Kind = kind;
        Id = id;
        FileName = fileName;
        ContentType = contentType;
        Inline = inline;
        IfMatch = ifMatch;
        CacheControl = cacheControl;
        TargetName = targetName;
    }

    public DownloadResolutionKind Kind { get; }
    public string? Id { get; }
    public string? FileName { get; }
    public string? ContentType { get; }
    public bool Inline { get; }
    public string? IfMatch { get; }
    public string? CacheControl { get; }
    public string? TargetName { get; }

    /// <summary>Authorizes the request and resolves the storage identifier and response metadata to stream.</summary>
    public static DownloadResolution Allow(
        string id,
        string? fileName = null,
        string? contentType = null,
        bool inline = false,
        string? ifMatch = null,
        string? cacheControl = null,
        string? targetName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return new DownloadResolution(
            DownloadResolutionKind.Allow,
            id,
            fileName,
            contentType,
            inline,
            ifMatch,
            cacheControl,
            targetName);
    }

    /// <summary>Signals that the requested file does not exist or should not be disclosed (HTTP 404).</summary>
    public static DownloadResolution NotFound() => new(DownloadResolutionKind.NotFound);

    /// <summary>Signals that the caller is not permitted to access this file (HTTP 403).</summary>
    public static DownloadResolution Forbid() => new(DownloadResolutionKind.Forbid);
}

/// <summary>Configures a minimal API streaming download route mapped with <see cref="UploadEndpoints.MapFileDownload(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder, string, DownloadEndpointOptions)"/>.</summary>
public sealed class DownloadEndpointOptions
{
    /// <summary>The registered name of the storage target.</summary>
    public string TargetName { get; set; } = string.Empty;

    /// <summary>Required ASP.NET Core authorization policy applied to the endpoint.</summary>
    public string AuthorizationPolicy { get; set; } = string.Empty;

    /// <summary>Route parameter name containing the requested file identifier (defaults to <c>id</c>).</summary>
    public string RouteIdParameter { get; set; } = "id";

    /// <summary>Default <c>Cache-Control</c> header emitted on responses (defaults to <c>private, no-store</c>).</summary>
    public string? CacheControl { get; set; } = "private, no-store";

    /// <summary>Enables RFC 9110 byte-range processing (<c>206 Partial Content</c>). Defaults to <c>true</c>.</summary>
    public bool EnableRangeProcessing { get; set; } = true;

    /// <summary>
    /// Optional callback invoked per request to authorize object ownership (preventing IDOR) and map a public route ID
    /// to a storage receipt ID, verified MIME type, and original filename.
    /// </summary>
    public Func<HttpContext, string, CancellationToken, ValueTask<DownloadResolution>>? ResolveFileAsync { get; set; }
}
