using Grpc.Core;

namespace AdaskoTheBeAsT.FileTransfer.Source.Grpc;

/// <summary>Serializes <see cref="UploadProgress"/> updates onto a gRPC <see cref="IServerStreamWriter{TResponse}"/>.</summary>
public sealed class GrpcStreamUploadProgress<TResponse>(
    IServerStreamWriter<TResponse> responseStream,
    Func<UploadProgress, TResponse?> mapProgress) : IUploadProgress, IDisposable
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    /// <summary>Writes a mapped progress message to the gRPC response stream without overlapping concurrent writes.</summary>
    public async ValueTask ReportAsync(
        UploadProgress progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var message = mapProgress(progress);
        if (message is null)
        {
            return;
        }

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await responseStream.WriteAsync(message, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Writes a final response message after acquiring the stream write lock.</summary>
    public async Task WriteFinalAsync(
        TResponse message,
        CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await responseStream.WriteAsync(message, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public void Dispose() => _writeLock.Dispose();
}
