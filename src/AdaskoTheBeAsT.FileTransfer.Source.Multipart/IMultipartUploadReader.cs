using Microsoft.AspNetCore.Http;

namespace AdaskoTheBeAsT.FileTransfer.Source.Multipart;

/// <summary>Streams <c>multipart/form-data</c> file sections into caller-provided storage.</summary>
public interface IMultipartUploadReader
{
    /// <summary>
    /// Reads the request body once. Call before model binding or middleware reads the form.
    /// On failure, the reader attempts to delete all destinations it created, in reverse order.
    /// If cleanup also fails, an AggregateException contains the original and cleanup failures.
    /// An optional custom progress reporter participates in the operation; if it throws, the upload fails.
    /// </summary>
    Task<MultipartUploadResult> ReadAsync(
        HttpRequest request,
        IMultipartUploadStorage storage,
        MultipartUploadOptions? options = null,
        IMultipartUploadProgress? progress = null,
        CancellationToken cancellationToken = default);
}
