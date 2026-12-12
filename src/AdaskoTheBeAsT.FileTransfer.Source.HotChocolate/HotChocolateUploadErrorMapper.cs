using HotChocolate;

namespace AdaskoTheBeAsT.FileTransfer.Source.HotChocolate;

/// <summary>Maps <see cref="UploadRejectedException"/> failures to structured HotChocolate GraphQL errors.</summary>
public static class HotChocolateUploadErrorMapper
{
    public const string UploadErrorExtensionKey = "uploadError";

    /// <summary>Returns the stable GraphQL error code corresponding to <paramref name="error"/>.</summary>
    public static string ToErrorCode(UploadError error) => error switch
    {
        UploadError.InvalidUpload => "FILE_TRANSFER_INVALID_UPLOAD",
        UploadError.UnsupportedMediaType => "FILE_TRANSFER_UNSUPPORTED_MEDIA_TYPE",
        UploadError.TooLarge => "FILE_TRANSFER_TOO_LARGE",
        UploadError.MimeNotAllowed => "FILE_TRANSFER_MIME_NOT_ALLOWED",
        UploadError.Malware => "FILE_TRANSFER_MALWARE",
        UploadError.ScanIncomplete => "FILE_TRANSFER_SCAN_INCOMPLETE",
        UploadError.ScannerUnavailable => "FILE_TRANSFER_SCANNER_UNAVAILABLE",
        UploadError.Busy => "FILE_TRANSFER_BUSY",
        _ => "FILE_TRANSFER_INVALID_UPLOAD",
    };

    /// <summary>Converts an <see cref="UploadRejectedException"/> into a safe GraphQL <see cref="IError"/> without leaking internal details.</summary>
    public static IError ToError(UploadRejectedException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var name = error.Error.ToString();
        return ErrorBuilder.New()
            .SetMessage(name)
            .SetCode(ToErrorCode(error.Error))
            .SetExtension(UploadErrorExtensionKey, name)
            .Build();
    }

    /// <summary>Converts an <see cref="UploadRejectedException"/> into a <see cref="GraphQLException"/>.</summary>
    public static GraphQLException ToGraphQLException(UploadRejectedException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new GraphQLException(ToError(error));
    }
}
