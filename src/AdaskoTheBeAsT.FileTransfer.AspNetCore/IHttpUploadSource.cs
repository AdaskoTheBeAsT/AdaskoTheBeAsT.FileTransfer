using Microsoft.AspNetCore.Http;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

/// <summary>Ingests files and form fields from an HTTP request into a private staging workspace.</summary>
public interface IHttpUploadSource
{
    /// <summary>Default limits applied when a route or execution call does not supply explicit <see cref="UploadLimits"/>.</summary>
    UploadLimits DefaultLimits { get; }

    /// <summary>Configures request-level server features (such as maximum body size) before ingestion begins.</summary>
    void ConfigureRequest(
        HttpContext context,
        UploadLimits effectiveLimits);

    /// <summary>Wraps the progress sink for this source's reception accounting.</summary>
    IUploadProgress CreateProgress(
        HttpContext context,
        IUploadProgress progress);

    /// <summary>Reads incoming files into <paramref name="workspace"/> and returns any accompanying text fields.</summary>
    Task<IReadOnlyList<UploadField>> ReceiveAsync(
        HttpContext context,
        UploadWorkspace workspace,
        IUploadProgress progress,
        CancellationToken cancellationToken);
}
