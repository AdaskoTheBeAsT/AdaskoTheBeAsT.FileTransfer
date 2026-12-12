using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Grpc.Core;

namespace AdaskoTheBeAsT.FileTransfer.Source.Grpc;

/// <summary>Execution options selecting the named pipeline, storage target, and limits for a gRPC upload.</summary>
public sealed class GrpcUploadExecutionOptions
{
    /// <summary>Name of the registered <see cref="UploadPipeline"/>. Defaults to <see cref="FileTransferDefaults.DefaultPipelineName"/>.</summary>
    public string PipelineName { get; set; } = FileTransferDefaults.DefaultPipelineName;

    /// <summary>Name of the registered storage target (<see cref="IUploadStorage"/>).</summary>
    public string TargetName { get; set; } = "";

    /// <summary>Optional upload limits overriding the default 2 GiB streaming ceiling.</summary>
    public UploadLimits? Limits { get; set; }
}

/// <summary>Configuration for the built-in <see cref="FileTransferGrpcService"/>.</summary>
public sealed class GrpcUploadServiceOptions
{
    /// <summary>Name of the registered <see cref="UploadPipeline"/>. Defaults to <see cref="FileTransferDefaults.DefaultPipelineName"/>.</summary>
    public string PipelineName { get; set; } = FileTransferDefaults.DefaultPipelineName;

    /// <summary>Name of the registered storage target (<see cref="IUploadStorage"/>).</summary>
    public string TargetName { get; set; } = "";

    /// <summary>Optional name of the registered download target (<see cref="IDownloadStorage"/>). Defaults to <see cref="TargetName"/>.</summary>
    public string? DownloadTargetName { get; set; }

    /// <summary>ASP.NET Core authorization policy required to invoke the built-in gRPC upload service.</summary>
    public string AuthorizationPolicy { get; set; } = "";

    /// <summary>Optional upload limits overriding the default 2 GiB streaming ceiling.</summary>
    public UploadLimits? Limits { get; set; }
}

/// <summary>Normalized frame projected from a custom or built-in gRPC client stream message.</summary>
public readonly record struct GrpcUploadFrame(
    IncomingUpload? FileStart = null,
    ReadOnlyMemory<byte> Data = default,
    UploadField? Field = null,
    long? DeclaredLength = null,
    bool EndOfFile = false)
{
    /// <summary>Starts a new file in the upload batch, optionally supplying a positive declared byte length.</summary>
    public static GrpcUploadFrame StartFile(
        string fieldName,
        string fileName,
        long? declaredLength = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldName);
        ArgumentNullException.ThrowIfNull(fileName);
        return new GrpcUploadFrame(FileStart: new IncomingUpload(fieldName, fileName), DeclaredLength: declaredLength);
    }

    /// <summary>Appends a chunk of raw bytes to the currently open file.</summary>
    public static GrpcUploadFrame Chunk(ReadOnlyMemory<byte> data) => new(Data: data);

    /// <summary>Explicitly closes the currently open file before subsequent fields or files.</summary>
    public static GrpcUploadFrame EndFile() => new(EndOfFile: true);

    /// <summary>Adds an accompanying text metadata field to the upload batch.</summary>
    public static GrpcUploadFrame FormField(
        string name,
        string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);
        return new GrpcUploadFrame(Field: new UploadField(name, value));
    }
}

/// <summary>Streams files and metadata fields from any gRPC client stream through a named <see cref="UploadPipeline"/> and <see cref="IUploadStorage"/> target.</summary>
public interface IGrpcUploadExecutor
{
    /// <summary>Executes the gRPC upload stream against the configured pipeline and target.</summary>
    Task<UploadBatchResult> ExecuteAsync<TMessage>(
        IAsyncStreamReader<TMessage> requestStream,
        GrpcUploadExecutionOptions options,
        Func<TMessage, GrpcUploadFrame> readFrame,
        IUploadProgress? progress = null,
        CancellationToken cancellationToken = default);
}
