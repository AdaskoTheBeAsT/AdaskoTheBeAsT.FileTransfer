using Grpc.Core;

namespace AdaskoTheBeAsT.FileTransfer.Source.Grpc.Test;

internal sealed class GrpcFrameAsyncStreamReader(IReadOnlyList<GrpcUploadFrame> frames) : IAsyncStreamReader<GrpcUploadFrame>
{
    private int _index = -1;

    public GrpcUploadFrame Current => frames[_index];

    public Task<bool> MoveNext(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _index++;
        return Task.FromResult(_index < frames.Count);
    }
}
