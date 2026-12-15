using System.Diagnostics.CodeAnalysis;
using AdaskoTheBeAsT.Storage.Abstractions;

namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>
/// Optional capability-discovery contract implemented by storage adapters and decorators so callers can
/// resolve optional Layer 0 capabilities (such as <see cref="IServerSideCopyStorage"/>,
/// <see cref="IObjectTagStorage"/>, or <see cref="IPresignedUploadStorage"/>) without downcasting to concrete adapters.
/// </summary>
public interface IStorageCapabilityProvider
{
    bool TryGetCapability<TCapability>([NotNullWhen(true)] out TCapability? capability)
        where TCapability : class;
}

/// <summary>Resolves optional capabilities directly or through any <see cref="IStorageCapabilityProvider"/> decorator chain.</summary>
public static class StorageCapabilityResolver
{
    public static TCapability? TryResolve<TCapability>(object? storage)
        where TCapability : class
    {
        if (storage is TCapability direct)
        {
            return direct;
        }

        if (storage is IStorageCapabilityProvider provider
            && provider.TryGetCapability<TCapability>(out var capability))
        {
            return capability;
        }

        return null;
    }
}

/// <summary>
/// Adapts any Layer 0 <see cref="IWriteStorage"/> (from <c>AdaskoTheBeAsT.Storage.*</c>) to <see cref="IUploadStorage"/>.
/// </summary>
public sealed class StorageUploadAdapter(
    IWriteStorage storage,
    bool enforceHexGuidKey = true) : IUploadStorage, IStorageCapabilityProvider
{
    private readonly IWriteStorage _storage = storage ?? throw new ArgumentNullException(nameof(storage));

    /// <summary>Gets the underlying Layer 0 write storage.</summary>
    public IWriteStorage InnerStorage => _storage;

    /// <inheritdoc />
    public bool TryGetCapability<TCapability>([NotNullWhen(true)] out TCapability? capability)
        where TCapability : class
    {
        capability = StorageCapabilityResolver.TryResolve<TCapability>(_storage);
        return capability is not null;
    }

    /// <inheritdoc />
    public Task<StorageReceipt> StoreAsync(
        ValidatedUpload file,
        Stream source,
        CancellationToken cancellationToken) =>
        StoreCoreAsync(file, source, progress: null, cancellationToken);

    /// <inheritdoc />
    public Task<StorageReceipt> StoreAsync(
        ValidatedUpload file,
        Stream source,
        IProgress<long> progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return StoreCoreAsync(file, source, progress, cancellationToken);
    }

    /// <inheritdoc />
    public Task DeleteAsync(
        StorageReceipt receipt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        return _storage.DeleteAsync(ToLayer0Receipt(receipt), cancellationToken);
    }

    private async Task<StorageReceipt> StoreCoreAsync(
        ValidatedUpload file,
        Stream source,
        IProgress<long>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(file.Length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(file.Length, UploadLimits.MaximumFileBytes);

        var key = enforceHexGuidKey
            ? StorageObjectKeyValidator.ValidateHexGuidKey(_storage.StoreName, file.Key)
            : StorageObjectKeyValidator.ValidateAndNormalize(_storage.StoreName, file.Key);

        var request = new StorageWriteRequest(
            ObjectKey: key,
            ContentType: file.MimeType,
            Length: file.Length,
            Overwrite: false);

        var receipt = progress is null
            ? await _storage.WriteAsync(request, source, cancellationToken).ConfigureAwait(false)
            : await _storage.WriteAsync(request, source, progress, cancellationToken).ConfigureAwait(false);

        return FromLayer0Receipt(receipt);
    }

    internal static StorageWriteReceipt ToLayer0Receipt(StorageReceipt receipt)
    {
        if (receipt.Targets is null)
        {
            return new StorageWriteReceipt(receipt.Id, receipt.Version);
        }

        var targets = new StorageTargetWriteReceipt[receipt.Targets.Count];
        for (var i = 0; i < receipt.Targets.Count; i++)
        {
            var t = receipt.Targets[i];
            targets[i] = new StorageTargetWriteReceipt(
                t.TargetName,
                t.Succeeded,
                t.Receipt is null ? null : ToLayer0Receipt(t.Receipt),
                t.Error);
        }

        return new StorageWriteReceipt(receipt.Id, receipt.Version) { Targets = targets };
    }

    internal static StorageReceipt FromLayer0Receipt(StorageWriteReceipt receipt)
    {
        if (receipt.Targets is null)
        {
            return new StorageReceipt(receipt.Id, receipt.Version);
        }

        var targets = new StorageTargetReceipt[receipt.Targets.Count];
        for (var i = 0; i < receipt.Targets.Count; i++)
        {
            var t = receipt.Targets[i];
            targets[i] = new StorageTargetReceipt(
                t.TargetName,
                t.Succeeded,
                t.Receipt is null ? null : FromLayer0Receipt(t.Receipt),
                t.Error);
        }

        return new StorageReceipt(receipt.Id, receipt.Version) { Targets = targets };
    }
}

/// <summary>
/// Adapts any Layer 0 <see cref="IReadStorage"/> (from <c>AdaskoTheBeAsT.Storage.*</c>) to <see cref="IDownloadStorage"/>.
/// </summary>
public sealed class StorageDownloadAdapter(IReadStorage storage) : IDownloadStorage, IStorageCapabilityProvider
{
    private readonly IReadStorage _storage = storage ?? throw new ArgumentNullException(nameof(storage));

    /// <summary>Gets the underlying Layer 0 read storage.</summary>
    public IReadStorage InnerStorage => _storage;

    /// <inheritdoc />
    public bool TryGetCapability<TCapability>([NotNullWhen(true)] out TCapability? capability)
        where TCapability : class
    {
        capability = StorageCapabilityResolver.TryResolve<TCapability>(_storage);
        return capability is not null;
    }

    /// <inheritdoc />
    public async Task<DownloadResult> OpenReadAsync(
        DownloadRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();

        var layer0Request = new StorageReadRequest(
            ObjectKey: request.Id,
            Range: request.Range is { } r ? new StorageByteRange(r.From, r.To) : null,
            IfMatch: request.IfMatch)
        {
            Targets = request.Targets is { Count: > 0 } targets
                ? MapTargets(targets)
                : null,
            MatchTargetVersion = request.MatchTargetVersion,
        };

        StorageReadResult result;
        try
        {
            result = await _storage.OpenReadAsync(layer0Request, cancellationToken).ConfigureAwait(false);
        }
        catch (StorageException ex)
        {
            throw MapException(ex);
        }

        var contentRange = result.ContentRange is { } cr
            ? new DownloadContentRange(cr.From, cr.To, cr.TotalLength)
            : (DownloadContentRange?)null;

        return new DownloadResult(
            result.Content,
            new DownloadResultOptions
            {
                Length = result.Length,
                ContentType = result.ContentType,
                Version = result.Version,
                LastModified = result.LastModified,
                ContentRange = contentRange,
                SupportsRange = result.SupportsRange,
                DisposeAsync = result.DisposeAsync,
            })
        {
            TargetName = result.TargetName,
        };
    }

    private static StorageTargetWriteReceipt[] MapTargets(IReadOnlyList<StorageTargetReceipt> targets)
    {
        var mapped = new StorageTargetWriteReceipt[targets.Count];
        for (var i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            mapped[i] = new StorageTargetWriteReceipt(
                t.TargetName,
                t.Succeeded,
                t.Receipt is null ? null : StorageUploadAdapter.ToLayer0Receipt(t.Receipt),
                t.Error);
        }

        return mapped;
    }

    private static DownloadFailedException MapException(StorageException ex)
    {
        var error = ex.Error switch
        {
            StorageError.InvalidRequest or StorageError.InvalidObjectKey => DownloadError.InvalidRequest,
            StorageError.NotFound => DownloadError.NotFound,
            StorageError.PreconditionFailed => DownloadError.PreconditionFailed,
            StorageError.RangeNotSatisfiable => DownloadError.RangeNotSatisfiable,
            StorageError.UnsupportedRange => DownloadError.UnsupportedRange,
            _ => DownloadError.Unavailable,
        };

        return new DownloadFailedException(error, ex.Message, ex, ex.TotalLength);
    }
}
