using System.Globalization;
using AdaskoTheBeAsT.Storage.Abstractions;

namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Outcome of promoting a single quarantined file to its final destination.</summary>
public sealed record PromotionResult(
    StorageReceipt DestinationReceipt,
    string Strategy);

/// <summary>Immutable input passed to an <see cref="IUploadPromotionStrategy"/> for promoting one quarantined file.</summary>
public sealed record UploadPromotionContext(
    UploadJob Job,
    UploadJobFile File,
    IUploadStorage QuarantineUploadStorage,
    IDownloadStorage? QuarantineDownloadStorage,
    IUploadStorage DestinationUploadStorage);

/// <summary>
/// Pluggable OCP strategy that promotes a single verified clean quarantined file into final storage.
/// Register additional strategies in DI to support new promotion mechanisms without modifying <see cref="DefaultUploadPromotionService"/>.
/// </summary>
public interface IUploadPromotionStrategy
{
    string StrategyName { get; }

    /// <summary>Higher priority strategies are evaluated first when multiple strategies apply.</summary>
    int Priority { get; }

    /// <summary>
    /// When <see langword="true"/>, newly created destination receipts are rolled back if a later file in the batch fails,
    /// and quarantined copies are deleted best-effort once the whole batch commits.
    /// </summary>
    bool DeletesQuarantineAfterCommit { get; }

    bool CanPromote(UploadPromotionContext context);

    Task<PromotionResult> PromoteAsync(
        UploadPromotionContext context,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Promotes verified clean quarantined files to final storage by selecting the highest-priority applicable
/// <see cref="IUploadPromotionStrategy"/> (tag-in-place, zero-egress server-side copy, streaming fallback, or custom).
/// </summary>
public interface IUploadPromotionService
{
    Task<IReadOnlyList<UploadJobFile>> PromoteBatchAsync(
        UploadJob job,
        IUploadStorage quarantineUploadStorage,
        IDownloadStorage? quarantineDownloadStorage,
        IUploadStorage destinationUploadStorage,
        IUploadProgress? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Promotes clean objects in-place by stamping version-pinned tags via <see cref="IObjectTagStorage"/>.</summary>
public sealed class TagInPlacePromotionStrategy(TimeProvider? timeProvider = null) : IUploadPromotionStrategy
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public string StrategyName => "tag_in_place";

    public int Priority => 300;

    public bool DeletesQuarantineAfterCommit => false;

    public bool CanPromote(UploadPromotionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Job.PromotionMode == UploadPromotionMode.TagInPlace;
    }

    public async Task<PromotionResult> PromoteAsync(
        UploadPromotionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var tagStore = StorageCapabilityResolver.TryResolve<IObjectTagStorage>(context.QuarantineUploadStorage)
                       ?? StorageCapabilityResolver.TryResolve<IObjectTagStorage>(context.DestinationUploadStorage);
        if (tagStore is null)
        {
            throw new InvalidOperationException(
                "TagInPlace promotion requires a storage target implementing IObjectTagStorage.");
        }

        var tags = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["scan-verdict"] = "clean",
            ["scan-completed-utc"] = _timeProvider.GetUtcNow().ToString("O", CultureInfo.InvariantCulture),
            ["upload-job-id"] = context.Job.JobId.ToString("D"),
        };
        if (!string.IsNullOrWhiteSpace(context.File.File.Sha256))
        {
            tags["sha256"] = context.File.File.Sha256;
        }

        await tagStore.SetTagsAsync(
            context.File.QuarantineReceipt.Id,
            tags,
            expectedVersion: context.File.QuarantineReceipt.Version,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return new PromotionResult(context.File.QuarantineReceipt, StrategyName);
    }
}

/// <summary>Promotes clean objects with zero egress via <see cref="IServerSideCopyStorage"/> when quarantine and destination share a store.</summary>
public sealed class ServerSideCopyPromotionStrategy : IUploadPromotionStrategy
{
    public string StrategyName => "server_side_copy";

    public int Priority => 200;

    public bool DeletesQuarantineAfterCommit => true;

    public bool CanPromote(UploadPromotionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Job.PromotionMode != UploadPromotionMode.CopyAndDelete)
        {
            return false;
        }

        var quarantineCopy =
            StorageCapabilityResolver.TryResolve<IServerSideCopyStorage>(context.QuarantineUploadStorage);
        var destinationCopy =
            StorageCapabilityResolver.TryResolve<IServerSideCopyStorage>(context.DestinationUploadStorage);
        return destinationCopy is not null
               && (ReferenceEquals(quarantineCopy, destinationCopy)
                   || (quarantineCopy is not null
                       && string.Equals(
                           quarantineCopy.StoreName,
                           destinationCopy.StoreName,
                           StringComparison.Ordinal)));
    }

    public async Task<PromotionResult> PromoteAsync(
        UploadPromotionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var destinationCopy =
            StorageCapabilityResolver.TryResolve<IServerSideCopyStorage>(context.DestinationUploadStorage)
            ?? throw new InvalidOperationException(
                "ServerSideCopyPromotionStrategy requires an IServerSideCopyStorage destination.");

        var destinationKey = Guid.NewGuid().ToString("N");
        var copied = await destinationCopy.CopyAsync(
            sourceObjectKey: context.File.QuarantineReceipt.Id,
            destinationObjectKey: destinationKey,
            overwrite: false,
            expectedSourceVersion: context.File.QuarantineReceipt.Version,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return new PromotionResult(
            StorageUploadAdapter.FromLayer0Receipt(copied),
            StrategyName);
    }
}

/// <summary>Cross-store streaming promotion fallback enforcing TOCTOU <c>IfMatch</c> version pinning and byte-length verification.</summary>
public sealed class StreamingFallbackPromotionStrategy : IUploadPromotionStrategy
{
    public string StrategyName => "stream_fallback";

    public int Priority => 100;

    public bool DeletesQuarantineAfterCommit => true;

    public bool CanPromote(UploadPromotionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Job.PromotionMode == UploadPromotionMode.CopyAndDelete;
    }

    public async Task<PromotionResult> PromoteAsync(
        UploadPromotionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.QuarantineDownloadStorage is null)
        {
            throw new InvalidOperationException(
                $"Cross-store promotion for quarantine target '{context.Job.QuarantineTargetName}' requires a registered IDownloadStorage.");
        }

        await using var download = await context.QuarantineDownloadStorage.OpenReadAsync(
            new DownloadRequest(context.File.QuarantineReceipt.Id, IfMatch: context.File.QuarantineReceipt.Version),
            cancellationToken).ConfigureAwait(false);

        if (download.Length != context.File.File.Length)
        {
            throw new UploadRejectedException(
                UploadError.ScanIncomplete,
                $"Quarantined object '{context.File.QuarantineReceipt.Id}' length drifted from {context.File.File.Length} to {download.Length} bytes.");
        }

        var promotedFile = context.File.File with { Key = Guid.NewGuid().ToString("N") };
        var receipt = await context.DestinationUploadStorage
            .StoreAsync(promotedFile, download.Content, cancellationToken)
            .ConfigureAwait(false);

        return new PromotionResult(receipt, StrategyName);
    }
}

/// <summary>Default <see cref="IUploadPromotionService"/> coordinating pluggable <see cref="IUploadPromotionStrategy"/> instances with rollback and quarantine cleanup.</summary>
public sealed class DefaultUploadPromotionService : IUploadPromotionService
{
    private readonly IUploadPromotionStrategy[] _strategies;
    private readonly IQuarantineCleanupService _quarantineCleanup;

    public DefaultUploadPromotionService(
        IEnumerable<IUploadPromotionStrategy>? strategies = null,
        IQuarantineCleanupService? quarantineCleanup = null,
        TimeProvider? timeProvider = null)
    {
        var ordered = strategies?
            .Where(static s => s is not null)
            .OrderByDescending(static s => s.Priority)
            .ToArray();
        _strategies = ordered is { Length: > 0 }
            ? ordered
            : CreateDefaultStrategies(timeProvider).OrderByDescending(static s => s.Priority).ToArray();
        _quarantineCleanup = quarantineCleanup ?? DefaultQuarantineCleanupService.Instance;
    }

    public static IReadOnlyList<IUploadPromotionStrategy> CreateDefaultStrategies(TimeProvider? timeProvider = null) =>
    [
        new TagInPlacePromotionStrategy(timeProvider),
        new ServerSideCopyPromotionStrategy(),
        new StreamingFallbackPromotionStrategy(),
    ];

    public async Task<IReadOnlyList<UploadJobFile>> PromoteBatchAsync(
        UploadJob job,
        IUploadStorage quarantineUploadStorage,
        IDownloadStorage? quarantineDownloadStorage,
        IUploadStorage destinationUploadStorage,
        IUploadProgress? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(quarantineUploadStorage);
        ArgumentNullException.ThrowIfNull(destinationUploadStorage);

        var promoted = new List<UploadJobFile>(job.Files.Count);
        var createdDestinationReceipts = new List<StorageReceipt>(job.Files.Count);
        var filesToCleanFromQuarantine = new List<UploadJobFile>(job.Files.Count);
        var lastStrategyName = job.PromotionMode == UploadPromotionMode.TagInPlace ? "tag_in_place" : "copy_and_delete";

        try
        {
            for (var i = 0; i < job.Files.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = job.Files[i];
                var fileNumber = i + 1;

                await UploadPipeline.ReportAsync(
                    progress,
                    new UploadProgress(UploadStage.Promoting, fileNumber, TotalBytes: item.File.Length),
                    cancellationToken).ConfigureAwait(false);
                await UploadPipeline.ReportFileAsync(
                    progress,
                    new UploadFileProgress(
                        fileNumber,
                        UploadStage.Promoting,
                        UploadFileStageStatus.InProgress,
                        0,
                        item.File.Length),
                    cancellationToken).ConfigureAwait(false);

                var context = new UploadPromotionContext(
                    job,
                    item,
                    quarantineUploadStorage,
                    quarantineDownloadStorage,
                    destinationUploadStorage);
                var strategy = SelectStrategy(context);
                lastStrategyName = strategy.StrategyName;

                var outcome = await strategy.PromoteAsync(context, cancellationToken).ConfigureAwait(false);

                if (strategy.DeletesQuarantineAfterCommit)
                {
                    createdDestinationReceipts.Add(outcome.DestinationReceipt);
                    filesToCleanFromQuarantine.Add(item);
                }

                promoted.Add(item with { DestinationReceipt = outcome.DestinationReceipt });
                FileTransferTelemetry.RecordPromotion(outcome.Strategy, "succeeded");

                await UploadPipeline.ReportFileAsync(
                    progress,
                    new UploadFileProgress(
                        fileNumber,
                        UploadStage.Promoting,
                        UploadFileStageStatus.Completed,
                        item.File.Length,
                        item.File.Length),
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            FileTransferTelemetry.RecordPromotion(lastStrategyName, "failed");

            for (var i = createdDestinationReceipts.Count - 1; i >= 0; i--)
            {
                try
                {
                    using var rollbackCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    await destinationUploadStorage
                        .DeleteAsync(createdDestinationReceipts[i], rollbackCts.Token)
                        .ConfigureAwait(false);
                }
                catch (Exception)
                {
                    /* Best-effort rollback of partial destination writes. */
                }
            }

            throw;
        }

        if (filesToCleanFromQuarantine.Count > 0)
        {
            await _quarantineCleanup.DeleteBestEffortAsync(
                quarantineUploadStorage,
                filesToCleanFromQuarantine,
                cancellationToken: CancellationToken.None).ConfigureAwait(false);
        }

        return promoted;
    }

    private IUploadPromotionStrategy SelectStrategy(UploadPromotionContext context)
    {
        for (var i = 0; i < _strategies.Length; i++)
        {
            if (_strategies[i].CanPromote(context))
            {
                return _strategies[i];
            }
        }

        throw new InvalidOperationException(
            $"No registered IUploadPromotionStrategy can promote file '{context.File.File.Key}' for mode '{context.Job.PromotionMode}'.");
    }
}
