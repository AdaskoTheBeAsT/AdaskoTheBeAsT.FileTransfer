using AdaskoTheBeAsT.FileTransfer.Source.Grpc.V1;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Source.Grpc;

/// <summary>Built-in gRPC upload and download service implementing <c>adaskothebeast.filetransfer.v1.FileTransferUpload</c>.</summary>
public sealed class FileTransferGrpcService : FileTransferUpload.FileTransferUploadBase
{
    private readonly IGrpcUploadExecutor _executor;
    private readonly IGrpcDownloadExecutor? _downloadExecutor;
    private readonly GrpcUploadServiceOptions _options;

    public FileTransferGrpcService(
        IGrpcUploadExecutor executor,
        GrpcUploadServiceOptions options)
        : this(executor, downloadExecutor: null, options)
    {
    }

    [ActivatorUtilitiesConstructor]
    public FileTransferGrpcService(
        IGrpcUploadExecutor executor,
        IGrpcDownloadExecutor? downloadExecutor,
        GrpcUploadServiceOptions options)
    {
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _downloadExecutor = downloadExecutor;
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public override async Task<UploadBatchResponse> Upload(
        IAsyncStreamReader<UploadChunkRequest> requestStream,
        ServerCallContext context)
    {
        try
        {
            var result = await _executor.ExecuteAsync(
                requestStream,
                CreateExecutionOptions(),
                ReadFrame,
                progress: null,
                cancellationToken: context.CancellationToken).ConfigureAwait(false);
            return ToProto(result);
        }
        catch (UploadRejectedException error)
        {
            throw GrpcUploadStatusMapper.ToRpcException(error);
        }
    }

    public override async Task UploadWithProgress(
        IAsyncStreamReader<UploadChunkRequest> requestStream,
        IServerStreamWriter<UploadProgressResponse> responseStream,
        ServerCallContext context)
    {
        using var streamProgress = new GrpcStreamUploadProgress<UploadProgressResponse>(
            responseStream,
            update => update.Stage == UploadStage.Completed ? null : ToProgressProto(update));

        try
        {
            var result = await _executor.ExecuteAsync(
                requestStream,
                CreateExecutionOptions(),
                ReadFrame,
                progress: streamProgress,
                cancellationToken: context.CancellationToken).ConfigureAwait(false);

            await streamProgress.WriteFinalAsync(
                new UploadProgressResponse
                {
                    Stage = UploadStage.Completed.ToString(),
                    Result = ToProto(result),
                },
                context.CancellationToken).ConfigureAwait(false);
        }
        catch (UploadRejectedException error)
        {
            throw GrpcUploadStatusMapper.ToRpcException(error);
        }
    }

    public override async Task Download(
        DownloadFileRequest request,
        IServerStreamWriter<DownloadChunkResponse> responseStream,
        ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_downloadExecutor is null)
        {
            throw new RpcException(new Status(StatusCode.Unimplemented, "Download executor is not configured."));
        }

        if (string.IsNullOrWhiteSpace(request.StorageId))
        {
            throw GrpcUploadStatusMapper.ToRpcException(
                new DownloadFailedException(DownloadError.InvalidRequest, "Storage ID is required."));
        }

        DownloadRange? range = null;
        if (request.HasRange)
        {
            if (request.RangeFrom < 0 || (request.HasRangeTo && request.RangeTo < request.RangeFrom))
            {
                throw GrpcUploadStatusMapper.ToRpcException(
                    new DownloadFailedException(DownloadError.InvalidRequest, "Invalid byte range."));
            }

            range = new DownloadRange(request.RangeFrom, request.HasRangeTo ? request.RangeTo : null);
        }

        var executionOptions = new GrpcDownloadExecutionOptions
        {
            TargetName =
                string.IsNullOrWhiteSpace(_options.DownloadTargetName)
                    ? _options.TargetName
                    : _options.DownloadTargetName,
            Id = request.StorageId,
            Range = range,
            IfMatch = string.IsNullOrWhiteSpace(request.IfMatch) ? null : request.IfMatch,
        };

        try
        {
            await _downloadExecutor.ExecuteAsync(
                responseStream,
                executionOptions,
                static result => new DownloadChunkResponse
                {
                    Metadata = new DownloadFileMetadata
                    {
                        HasLength = result.Length.HasValue,
                        Length = result.Length ?? 0,
                        ContentType = result.ContentType ?? string.Empty,
                        Version = result.Version ?? string.Empty,
                        IsPartial = result.IsPartial,
                        RangeFrom = result.ContentRange?.From ?? 0,
                        RangeTo = result.ContentRange?.To ?? 0,
                        TotalLength = result.ContentRange?.TotalLength ?? 0,
                        SupportsRange = result.SupportsRange,
                    },
                },
                static chunk => new DownloadChunkResponse
                {
                    Data = ByteString.CopyFrom(chunk.Span),
                },
                progress: null,
                cancellationToken: context.CancellationToken).ConfigureAwait(false);
        }
        catch (DownloadFailedException error)
        {
            throw GrpcUploadStatusMapper.ToRpcException(error);
        }
    }

    private GrpcUploadExecutionOptions CreateExecutionOptions() => new()
    {
        PipelineName = _options.PipelineName,
        TargetName = _options.TargetName,
        Limits = _options.Limits,
    };

    private static GrpcUploadFrame ReadFrame(UploadChunkRequest request) => request.PayloadCase switch
    {
        UploadChunkRequest.PayloadOneofCase.Header => GrpcUploadFrame.StartFile(
            string.IsNullOrWhiteSpace(request.Header.FieldName) ? "file" : request.Header.FieldName,
            request.Header.FileName ?? string.Empty,
            request.Header.DeclaredLength > 0
                ? request.Header.DeclaredLength
                : (request.Header.DeclaredLength < 0 ? request.Header.DeclaredLength : null)),
        UploadChunkRequest.PayloadOneofCase.Data => GrpcUploadFrame.Chunk(request.Data.Memory),
        UploadChunkRequest.PayloadOneofCase.Field => GrpcUploadFrame.FormField(request.Field.Name, request.Field.Value),
        UploadChunkRequest.PayloadOneofCase.EndFile => GrpcUploadFrame.EndFile(),
        _ => throw new UploadRejectedException(
            UploadError.InvalidUpload,
            "Upload chunk request payload must not be empty."),
    };

    private static UploadProgressResponse ToProgressProto(UploadProgress update)
    {
        var response = new UploadProgressResponse
        {
            Stage = update.Stage.ToString(),
            FileNumber = update.FileNumber ?? 0,
            Bytes = update.Bytes ?? 0,
            TotalBytes = update.TotalBytes ?? 0,
            HasPercentage = update.Percentage.HasValue,
            Percentage = update.Percentage ?? 0,
        };
        return response;
    }

    private static UploadBatchResponse ToProto(UploadBatchResult result)
    {
        var response = new UploadBatchResponse();
        foreach (var stored in result.Files)
        {
            response.Files.Add(
                new StoredUploadMessage
                {
                    Key = stored.File.Key,
                    FieldName = stored.File.Original.FieldName,
                    FileName = stored.File.Original.FileName,
                    MimeType = stored.File.MimeType,
                    Length = stored.File.Length,
                    StorageId = stored.Storage.Id,
                    StorageVersion = stored.Storage.Version ?? string.Empty,
                });
        }

        foreach (var field in result.Fields)
        {
            response.Fields.Add(
                new UploadFieldMessage
                {
                    Name = field.Name,
                    Value = field.Value,
                });
        }

        return response;
    }
}
