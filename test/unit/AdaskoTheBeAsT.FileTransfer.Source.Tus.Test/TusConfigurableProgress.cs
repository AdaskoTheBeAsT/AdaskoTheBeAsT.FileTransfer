namespace AdaskoTheBeAsT.FileTransfer.Source.Tus.Test;

internal sealed class TusConfigurableProgress(
    Func<UploadProgress, CancellationToken, ValueTask> onReport) : IUploadProgress, IUploadProgressNotifier
{
    public List<UploadProgress> Reported { get; } = [];

    public IUploadProgress ForUser(
        string userId,
        Guid operationId) => this;

    public ValueTask ReportAsync(
        UploadProgress progress,
        CancellationToken cancellationToken)
    {
        Reported.Add(progress);
        return onReport(progress, cancellationToken);
    }
}
