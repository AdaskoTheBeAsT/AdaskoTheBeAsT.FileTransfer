namespace AdaskoTheBeAsT.FileTransfer.Notification.Sse;

/// <summary>
/// <see cref="IUploadProgressTransport"/> publishing unified batch, file, and storage-target progress events
/// to <see cref="IUploadProgressStreamPublisher"/> for Server-Sent Events delivery.
/// </summary>
public sealed class SseUploadProgressTransport(IUploadProgressStreamPublisher publisher) : IUploadProgressTransport
{
    private readonly IUploadProgressStreamPublisher _publisher =
        publisher ?? throw new ArgumentNullException(nameof(publisher));

    public IUploadProgress ForUser(
        string userId,
        Guid operationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return new Reporter(_publisher, userId, operationId);
    }

    private sealed class Reporter(
        IUploadProgressStreamPublisher publisher,
        string userId,
        Guid operationId)
        : IUploadFileProgress, IUploadMimeDetectorProgress, IUploadScannerProgress, IUploadStorageProgress
    {
        public ValueTask ReportAsync(
            UploadProgress progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(progress);
            return publisher.PublishAsync(
                userId,
                new UploadProgressStreamMessage(
                    UploadNotificationEventNames.UploadProgress,
                    operationId,
                    UploadProgressEvent.From(operationId, progress)),
                cancellationToken);
        }

        public ValueTask ReportFileAsync(
            UploadFileProgress progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(progress);
            return publisher.PublishAsync(
                userId,
                new UploadProgressStreamMessage(
                    UploadNotificationEventNames.UploadFileProgress,
                    operationId,
                    UploadFileProgressEvent.From(operationId, progress)),
                cancellationToken);
        }

        public ValueTask ReportMimeDetectorAsync(
            UploadMimeDetectorProgress progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(progress);
            return publisher.PublishAsync(
                userId,
                new UploadProgressStreamMessage(
                    UploadNotificationEventNames.UploadMimeDetectorProgress,
                    operationId,
                    UploadMimeDetectorProgressEvent.From(operationId, progress)),
                cancellationToken);
        }

        public ValueTask ReportScannerAsync(
            UploadScannerProgress progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(progress);
            return publisher.PublishAsync(
                userId,
                new UploadProgressStreamMessage(
                    UploadNotificationEventNames.UploadScannerProgress,
                    operationId,
                    UploadScannerProgressEvent.From(operationId, progress)),
                cancellationToken);
        }

        public ValueTask ReportStorageTargetAsync(
            UploadStorageTargetProgress progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(progress);
            return publisher.PublishAsync(
                userId,
                new UploadProgressStreamMessage(
                    UploadNotificationEventNames.UploadStorageTargetProgress,
                    operationId,
                    UploadStorageTargetProgressEvent.From(operationId, progress)),
                cancellationToken);
        }
    }
}
