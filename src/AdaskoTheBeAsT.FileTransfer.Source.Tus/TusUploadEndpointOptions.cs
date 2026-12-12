using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.AspNetCore.Http;

namespace AdaskoTheBeAsT.FileTransfer.Source.Tus;

/// <summary>Configuration for mapping a Tus 1.0.0 resumable upload endpoint group.</summary>
public sealed class TusUploadEndpointOptions
{
    /// <summary>Name of the registered <see cref="ITusUploadStore"/>.</summary>
    public string StoreName { get; set; } = "default";

    /// <summary>Name of the registered <see cref="UploadPipeline"/>. Defaults to <see cref="FileTransferDefaults.DefaultPipelineName"/>.</summary>
    public string PipelineName { get; set; } = FileTransferDefaults.DefaultPipelineName;

    /// <summary>Name of the registered storage target (<see cref="IUploadStorage"/>).</summary>
    public string TargetName { get; set; } = "";

    /// <summary>ASP.NET Core authorization policy required for all Tus operations on this route group.</summary>
    public string AuthorizationPolicy { get; set; } = "";

    /// <summary>Optional upload limits overriding the default 2 GiB ceiling (effective per-file limit is also capped by the scanner).</summary>
    public UploadLimits? Limits { get; set; }

    /// <summary>Lifetime of an incomplete resumable upload session before expiration.</summary>
    public TimeSpan SessionExpiration { get; set; } = TimeSpan.FromHours(24);

    /// <summary>Optional callback invoked after the completed file passes MIME detection, malware scanning, and final storage.</summary>
    public Func<HttpContext, UploadBatchResult, CancellationToken, ValueTask>? OnCompletedAsync { get; set; }
}
