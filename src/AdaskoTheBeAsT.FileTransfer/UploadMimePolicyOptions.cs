namespace AdaskoTheBeAsT.FileTransfer;

public sealed class UploadMimePolicyOptions
{
    /// <summary>At least one exact media type, without parameters or wildcards.</summary>
    public required string[] AllowedMimeTypes { get; init; }

    /// <summary>
    /// When <see langword="true"/>, rejects uploads whose original file name extension is missing or
    /// does not match the detected MIME type. Defaults to <see langword="false"/>.
    /// </summary>
    public bool RequireExtensionMatch { get; init; }
}
