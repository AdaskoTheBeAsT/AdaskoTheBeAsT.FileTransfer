using Grpc.Core;

namespace AdaskoTheBeAsT.FileTransfer.Source.Grpc;

/// <summary>Maps <see cref="UploadRejectedException"/> failures to standard gRPC <see cref="RpcException"/> status codes.</summary>
public static class GrpcUploadStatusMapper
{
    public const string ErrorTrailerKey = "upload-error";
    public const string DownloadErrorTrailerKey = "download-error";

    /// <summary>Converts an <see cref="UploadRejectedException"/> into an <see cref="RpcException"/> with an <c>upload-error</c> trailer.</summary>
    public static RpcException ToRpcException(UploadRejectedException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var code = error.Error switch
        {
            UploadError.TooLarge => StatusCode.ResourceExhausted,
            UploadError.Malware or UploadError.ScanIncomplete => StatusCode.FailedPrecondition,
            UploadError.ScannerUnavailable or UploadError.Busy => StatusCode.Unavailable,
            _ => StatusCode.InvalidArgument,
        };

        var trailers = new Metadata
        {
            { ErrorTrailerKey, error.Error.ToString() },
        };
        return new RpcException(new Status(code, error.Error.ToString()), trailers);
    }

    /// <summary>Converts a <see cref="DownloadFailedException"/> into an <see cref="RpcException"/> with a <c>download-error</c> trailer.</summary>
    public static RpcException ToRpcException(DownloadFailedException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var code = error.Error switch
        {
            DownloadError.NotFound => StatusCode.NotFound,
            DownloadError.PreconditionFailed => StatusCode.FailedPrecondition,
            DownloadError.RangeNotSatisfiable => StatusCode.OutOfRange,
            DownloadError.UnsupportedRange => StatusCode.Unimplemented,
            DownloadError.Unavailable => StatusCode.Unavailable,
            _ => StatusCode.InvalidArgument,
        };

        var trailers = new Metadata
        {
            { DownloadErrorTrailerKey, error.Error.ToString() },
        };
        return new RpcException(new Status(code, error.Error.ToString()), trailers);
    }
}
