namespace AdaskoTheBeAsT.FileTransfer.Source.Multipart;

public enum MultipartUploadError
{
    UnsupportedMediaType,
    InvalidMultipart,
    RequestTooLarge,
    FileTooLarge,
    FieldTooLarge,
    TooManyFiles,
    TooManyFields,
}

/// <summary>A request rejected by the multipart reader or the configured upload limits.</summary>
public sealed class MultipartUploadException : IOException
{
    internal MultipartUploadException(
        MultipartUploadError error,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Error = error;
    }

    public MultipartUploadError Error { get; }
}
