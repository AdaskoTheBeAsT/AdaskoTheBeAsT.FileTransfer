using Microsoft.AspNetCore.SignalR;

namespace AdaskoTheBeAsT.FileTransfer.Notification.SignalR;

/// <summary>
/// <see cref="IUploadProgressTransport"/> delivering unified batch, file, and storage-target progress events
/// exclusively to <c>Clients.User(userId)</c> via <see cref="UploadProgressHub"/>.
/// </summary>
public sealed class SignalRUploadProgressTransport(IHubContext<UploadProgressHub> hub) : IUploadProgressTransport
{
    private readonly IHubContext<UploadProgressHub> _hub = hub ?? throw new ArgumentNullException(nameof(hub));

    /// <summary>Uses the same trusted user ID as the configured SignalR <see cref="IUserIdProvider"/>.</summary>
    public IUploadProgress ForUser(
        string userId,
        Guid operationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return new Reporter(_hub.Clients.User(userId), operationId);
    }

    private sealed class Reporter(
        IClientProxy client,
        Guid operationId)
        : IUploadFileProgress, IUploadMimeDetectorProgress, IUploadScannerProgress, IUploadStorageProgress
    {
        private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(2);

        public async ValueTask ReportAsync(
            UploadProgress progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(progress);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(SendTimeout);
            await client.SendAsync(
                UploadNotificationEventNames.UploadProgress,
                UploadProgressEvent.From(operationId, progress),
                timeout.Token).ConfigureAwait(false);
        }

        public async ValueTask ReportFileAsync(
            UploadFileProgress progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(progress);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(SendTimeout);
            await client.SendAsync(
                UploadNotificationEventNames.UploadFileProgress,
                UploadFileProgressEvent.From(operationId, progress),
                timeout.Token).ConfigureAwait(false);
        }

        public async ValueTask ReportMimeDetectorAsync(
            UploadMimeDetectorProgress progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(progress);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(SendTimeout);
            await client.SendAsync(
                UploadNotificationEventNames.UploadMimeDetectorProgress,
                UploadMimeDetectorProgressEvent.From(operationId, progress),
                timeout.Token).ConfigureAwait(false);
        }

        public async ValueTask ReportScannerAsync(
            UploadScannerProgress progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(progress);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(SendTimeout);
            await client.SendAsync(
                UploadNotificationEventNames.UploadScannerProgress,
                UploadScannerProgressEvent.From(operationId, progress),
                timeout.Token).ConfigureAwait(false);
        }

        public async ValueTask ReportStorageTargetAsync(
            UploadStorageTargetProgress progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(progress);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(SendTimeout);
            await client.SendAsync(
                UploadNotificationEventNames.UploadStorageTargetProgress,
                UploadStorageTargetProgressEvent.From(operationId, progress),
                timeout.Token).ConfigureAwait(false);
        }
    }
}
