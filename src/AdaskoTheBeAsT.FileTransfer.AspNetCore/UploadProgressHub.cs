using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

[Authorize]
public sealed class UploadProgressHub : Hub;

/// <summary>Creates per-user, per-operation <see cref="IUploadProgress"/> sinks (DIP abstraction over SignalR or custom transports).</summary>
public interface IUploadProgressNotifier
{
    IUploadProgress ForUser(
        string userId,
        Guid operationId);
}

public sealed class SignalRUploadProgress(IHubContext<UploadProgressHub> hub) : IUploadProgressNotifier
{
    /// <summary>Uses the same trusted user ID as the configured SignalR IUserIdProvider.</summary>
    public IUploadProgress ForUser(
        string userId,
        Guid operationId) => new Reporter(hub.Clients.User(userId), operationId);

    private sealed class Reporter(
        IClientProxy client,
        Guid operationId) : IUploadFileProgress, IUploadStorageProgress
    {
        public async ValueTask ReportAsync(
            UploadProgress progress,
            CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            var stage = progress.Stage.ToString();
            await Task.WhenAll(
                client.SendAsync(
                    "UploadProgressDetailed",
                    operationId,
                    stage,
                    progress.FileNumber,
                    progress.Bytes,
                    progress.TotalBytes,
                    progress.Percentage,
                    timeout.Token),
                client.SendAsync(
                    "UploadProgress",
                    operationId,
                    stage,
                    progress.FileNumber,
                    progress.Bytes,
                    progress.TotalBytes,
                    timeout.Token)).ConfigureAwait(false);
        }

        public async ValueTask ReportFileAsync(
            UploadFileProgress progress,
            CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            await client.SendAsync(
                "UploadFileProgress",
                new FileEvent(
                    operationId,
                    progress.FileNumber,
                    progress.Stage.ToString(),
                    progress.Status.ToString(),
                    progress.Bytes,
                    progress.TotalBytes,
                    progress.Percentage),
                timeout.Token).ConfigureAwait(false);
        }

        public async ValueTask ReportStorageTargetAsync(
            UploadStorageTargetProgress progress,
            CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            await client.SendAsync(
                "UploadStorageTargetProgress",
                new StorageTargetEvent(
                    operationId,
                    progress.FileNumber,
                    progress.TargetName,
                    progress.Status.ToString(),
                    progress.Bytes,
                    progress.TotalBytes,
                    progress.Percentage,
                    progress.AggregatedAverageBytes,
                    progress.AggregatedAveragePercentage,
                    progress.Error),
                timeout.Token).ConfigureAwait(false);
        }
    }

    private sealed record FileEvent(
        [property: JsonPropertyName("operationId")]
        Guid OperationId,
        [property: JsonPropertyName("fileNumber")]
        int FileNumber,
        [property: JsonPropertyName("stage")] string Stage,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("bytes")] long? Bytes,
        [property: JsonPropertyName("totalBytes")]
        long? TotalBytes,
        [property: JsonPropertyName("percentage")]
        int? Percentage);

    private sealed record StorageTargetEvent(
        [property: JsonPropertyName("operationId")]
        Guid OperationId,
        [property: JsonPropertyName("fileNumber")]
        int FileNumber,
        [property: JsonPropertyName("targetName")]
        string TargetName,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("bytes")] long? Bytes,
        [property: JsonPropertyName("totalBytes")]
        long? TotalBytes,
        [property: JsonPropertyName("percentage")]
        int? Percentage,
        [property: JsonPropertyName("aggregatedAverageBytes")]
        long? AggregatedAverageBytes,
        [property: JsonPropertyName("aggregatedAveragePercentage")]
        int? AggregatedAveragePercentage,
        [property: JsonPropertyName("error")] string? Error);
}
