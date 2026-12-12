namespace AdaskoTheBeAsT.FileTransfer;

public sealed class UploadStagingOptions
{
    /// <summary>A private, application-owned directory outside the web root.</summary>
    public required string Directory { get; init; }

    /// <summary>Total bytes that concurrent requests can reserve in this staging directory.</summary>
    public long ByteBudget { get; init; } = 10L * 1024 * 1024 * 1024;

    /// <summary>Maximum number of concurrent staging workspaces.</summary>
    public int MaxConcurrent { get; init; } = 4;

    /// <summary>
    /// When <see langword="true"/> (default), computes an incremental lowercase hex SHA-256 digest while writing
    /// each staged file and exposes it on <see cref="ValidatedUpload.Sha256"/>.
    /// </summary>
    public bool ComputeSha256 { get; init; } = true;
}
