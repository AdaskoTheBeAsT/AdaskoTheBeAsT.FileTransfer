using AdaskoTheBeAsT.FileTransfer.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

/// <summary>Selects a named source, pipeline, target, and authorization policy for an HTTP upload endpoint.</summary>
public sealed class UploadEndpointOptions
{
    /// <summary>Name of the registered <see cref="IHttpUploadSource"/> used to read incoming files.</summary>
    public string SourceName { get; set; } = string.Empty;

    /// <summary>Name of the registered <see cref="IUploadStorage"/> target where validated files are persisted.</summary>
    public string TargetName { get; set; } = string.Empty;

    /// <summary>Authorization policy required for this endpoint.</summary>
    public string AuthorizationPolicy { get; set; } = string.Empty;

    /// <summary>Name of the registered <see cref="UploadPipeline"/>. Defaults to <see cref="FileTransferDefaults.DefaultPipelineName"/>.</summary>
    public string PipelineName { get; set; } = FileTransferDefaults.DefaultPipelineName;

    /// <summary>Optional per-route limit override. When omitted, the source's <see cref="IHttpUploadSource.DefaultLimits"/> is used.</summary>
    public UploadLimits? Limits { get; set; }
}

/// <summary>Selects a named source, pipeline, and target when invoking <see cref="IHttpUploadExecutor"/> directly.</summary>
public sealed class UploadExecutionOptions
{
    /// <summary>Name of the registered <see cref="IHttpUploadSource"/> used to read incoming files.</summary>
    public string SourceName { get; set; } = string.Empty;

    /// <summary>Name of the registered <see cref="IUploadStorage"/> target where validated files are persisted.</summary>
    public string TargetName { get; set; } = string.Empty;

    /// <summary>Name of the registered <see cref="UploadPipeline"/>. Defaults to <see cref="FileTransferDefaults.DefaultPipelineName"/>.</summary>
    public string PipelineName { get; set; } = FileTransferDefaults.DefaultPipelineName;

    /// <summary>Optional limit override. When omitted, the source's <see cref="IHttpUploadSource.DefaultLimits"/> is used.</summary>
    public UploadLimits? Limits { get; set; }
}
