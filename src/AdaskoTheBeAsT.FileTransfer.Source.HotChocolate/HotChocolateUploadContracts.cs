using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using HotChocolate.Types;

namespace AdaskoTheBeAsT.FileTransfer.Source.HotChocolate;

/// <summary>Default pipeline, target, and limits used by <see cref="IHotChocolateUploadExecutor"/> when a mutation omits per-call options.</summary>
public sealed class HotChocolateUploadOptions
{
    public string PipelineName { get; set; } = FileTransferDefaults.DefaultPipelineName;

    public string TargetName { get; set; } = "";

    public UploadLimits? Limits { get; set; }
}

/// <summary>Per-mutation options for executing GraphQL file uploads through <see cref="IHotChocolateUploadExecutor"/>.</summary>
public sealed class HotChocolateUploadExecutionOptions
{
    public string? PipelineName { get; init; }

    public string? TargetName { get; init; }

    public UploadLimits? Limits { get; init; }

    public string FieldName { get; init; } = "file";

    public IReadOnlyList<UploadField>? Fields { get; init; }
}

/// <summary>Executes HotChocolate <see cref="IFile"/> uploads through named FileTransfer pipelines and storage targets.</summary>
public interface IHotChocolateUploadExecutor
{
    /// <summary>Executes a single GraphQL <see cref="IFile"/> upload through the configured pipeline and target.</summary>
    Task<UploadBatchResult> ExecuteAsync(
        IFile file,
        HotChocolateUploadExecutionOptions? options = null,
        IUploadProgress? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Executes one or more GraphQL <see cref="IFile"/> uploads through the configured pipeline and target.</summary>
    Task<UploadBatchResult> ExecuteAsync(
        IEnumerable<IFile> files,
        HotChocolateUploadExecutionOptions? options = null,
        IUploadProgress? progress = null,
        CancellationToken cancellationToken = default);
}
