namespace AdaskoTheBeAsT.FileTransfer.AspNetCore.Test;

internal sealed class MinimalProgressSink : IUploadProgress
{
    public List<UploadProgress> Progresses { get; } = [];

    public ValueTask ReportAsync(
        UploadProgress progress,
        CancellationToken cancellationToken)
    {
        Progresses.Add(progress);
        return ValueTask.CompletedTask;
    }
}
