namespace AdaskoTheBeAsT.FileTransfer.Source.Multipart;

public enum MultipartUploadStage
{
    Started,
    Transferring,
    Completed,
}

/// <summary>
/// Reports written file bytes, not multipart overhead. RequestContentLength includes overhead
/// when present and is not the sum of file sizes. FileNumber is one-based, or null outside a file.
/// </summary>
public sealed record MultipartUploadProgress(
    MultipartUploadStage Stage,
    int? FileNumber,
    long FileBytesWritten,
    long TotalFileBytesWritten,
    long? RequestContentLength)
{
    public long? DeclaredFileBytes { get; init; }
}

public interface IMultipartUploadProgress
{
    ValueTask ReportAsync(
        MultipartUploadProgress progress,
        CancellationToken cancellationToken);
}

/// <summary>Progress for one file section. TotalBytes is the declared size, or the actual size on completion.</summary>
public sealed record MultipartFileProgress(
    int FileNumber,
    long BytesWritten,
    long? TotalBytes,
    bool Completed);

public interface IMultipartUploadFileProgress : IMultipartUploadProgress
{
    ValueTask ReportFileAsync(
        MultipartFileProgress progress,
        CancellationToken cancellationToken);
}
