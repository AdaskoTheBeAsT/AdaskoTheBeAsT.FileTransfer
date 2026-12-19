namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>
/// Default <see cref="IUploadProgressNotifier"/> composing zero, one, or many <see cref="IUploadProgressTransport"/>
/// registrations with per-transport fault isolation and full <see cref="IUploadFileProgress"/> /
/// <see cref="IUploadStorageProgress"/> forwarding.
/// </summary>
public sealed class CompositeUploadProgressNotifier : IUploadProgressNotifier
{
    private readonly IUploadProgressTransport[] _transports;

    public CompositeUploadProgressNotifier(IEnumerable<IUploadProgressTransport> transports)
    {
        ArgumentNullException.ThrowIfNull(transports);
        var list = new List<IUploadProgressTransport>();
        foreach (var transport in transports)
        {
            if (transport is null)
            {
                throw new ArgumentException(
                    "Upload progress transports cannot contain null entries.",
                    nameof(transports));
            }

            list.Add(transport);
        }

        _transports = list.ToArray();
    }

    public IUploadProgress ForUser(
        string userId,
        Guid operationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        if (_transports.Length == 0)
        {
            return NullUploadProgress.Instance;
        }

        if (_transports.Length == 1)
        {
            return _transports[0].ForUser(userId, operationId) ?? NullUploadProgress.Instance;
        }

        var sinks = new List<IUploadProgress>(_transports.Length);
        for (var i = 0; i < _transports.Length; i++)
        {
            try
            {
                if (_transports[i].ForUser(userId, operationId) is { } sink)
                {
                    sinks.Add(sink);
                }
            }
            catch (Exception)
            {
                // Isolate transport sink creation failures so sibling transports still receive progress.
            }
        }

        return sinks.Count switch
        {
            0 => NullUploadProgress.Instance,
            1 => sinks[0],
            _ => new CompositeUploadProgress(sinks.ToArray()),
        };
    }

    private sealed class CompositeUploadProgress(IUploadProgress[] sinks)
        : IUploadFileProgress, IUploadMimeDetectorProgress, IUploadScannerProgress, IUploadStorageProgress
    {
        public ValueTask ReportAsync(
            UploadProgress progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(progress);
            return FanOutAsync(
                sinks,
                (
                    sink,
                    token) => sink.ReportAsync(progress, token),
                cancellationToken);
        }

        public ValueTask ReportFileAsync(
            UploadFileProgress progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(progress);
            return FanOutAsync(
                sinks,
                (
                    sink,
                    token) => sink is IUploadFileProgress fileSink
                    ? fileSink.ReportFileAsync(progress, token)
                    : ValueTask.CompletedTask,
                cancellationToken);
        }

        public ValueTask ReportMimeDetectorAsync(
            UploadMimeDetectorProgress progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(progress);
            return FanOutAsync(
                sinks,
                (
                    sink,
                    token) => sink is IUploadMimeDetectorProgress detectorSink
                    ? detectorSink.ReportMimeDetectorAsync(progress, token)
                    : ValueTask.CompletedTask,
                cancellationToken);
        }

        public ValueTask ReportScannerAsync(
            UploadScannerProgress progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(progress);
            return FanOutAsync(
                sinks,
                (
                    sink,
                    token) => sink is IUploadScannerProgress scannerSink
                    ? scannerSink.ReportScannerAsync(progress, token)
                    : ValueTask.CompletedTask,
                cancellationToken);
        }

        public ValueTask ReportStorageTargetAsync(
            UploadStorageTargetProgress progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(progress);
            return FanOutAsync(
                sinks,
                (
                    sink,
                    token) => sink is IUploadStorageProgress storageSink
                    ? storageSink.ReportStorageTargetAsync(progress, token)
                    : ValueTask.CompletedTask,
                cancellationToken);
        }

        private static async ValueTask FanOutAsync(
            IUploadProgress[] targets,
            Func<IUploadProgress, CancellationToken, ValueTask> invoke,
            CancellationToken cancellationToken)
        {
            var tasks = new Task[targets.Length];
            for (var i = 0; i < targets.Length; i++)
            {
                tasks[i] = SafeInvokeAsync(targets[i], invoke, cancellationToken);
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        private static async Task SafeInvokeAsync(
            IUploadProgress target,
            Func<IUploadProgress, CancellationToken, ValueTask> invoke,
            CancellationToken cancellationToken)
        {
            try
            {
                await invoke(target, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Isolate per-transport delivery failures so one failing transport does not impact others.
            }
        }
    }
}
