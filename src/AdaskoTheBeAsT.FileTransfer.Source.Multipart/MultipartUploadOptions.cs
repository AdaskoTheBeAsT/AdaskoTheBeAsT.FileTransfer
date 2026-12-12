namespace AdaskoTheBeAsT.FileTransfer.Source.Multipart;

/// <summary>Application-level limits for one multipart request.</summary>
public sealed record MultipartUploadOptions
{
    /// <summary>Default maximum file size: 2 GiB.</summary>
    public const long DefaultMaxFileBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>Default maximum request size: 2 GiB plus 1 MiB for multipart overhead.</summary>
    public const long DefaultMaxRequestBytes = DefaultMaxFileBytes + 1024 * 1024;

    public long MaxRequestBytes { get; init; } = DefaultMaxRequestBytes;

    public long MaxFileBytes { get; init; } = DefaultMaxFileBytes;

    public int MaxFieldBytes { get; init; } = 64 * 1024;

    public int MaxFiles { get; init; } = 32;

    public int MaxFields { get; init; } = 32;

    /// <summary>Requires a first field named __uploadFileSizes containing a JSON array of sizes in file order.</summary>
    public bool RequireFileSizeManifest { get; init; }

    /// <summary>Minimum time between intermediate notifications. Zero reports every write.</summary>
    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxRequestBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxFileBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxFileBytes, DefaultMaxFileBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(MaxFieldBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(MaxFiles);
        ArgumentOutOfRangeException.ThrowIfNegative(MaxFields);
        ArgumentOutOfRangeException.ThrowIfLessThan(ProgressInterval, TimeSpan.Zero);
    }
}
