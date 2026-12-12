namespace AdaskoTheBeAsT.FileTransfer.Source.Multipart;

// Does not take ownership of the HTTP request body and never asks for more than the remaining budget.
internal sealed class LimitedRequestStream(
    Stream inner,
    long limit) : Stream
{
    private long _remaining = limit;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(
        byte[] buffer,
        int offset,
        int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer) => Count(inner.Read(buffer[..ReadSize(buffer.Length)]));

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default) =>
        Count(await inner.ReadAsync(buffer[..ReadSize(buffer.Length)], cancellationToken).ConfigureAwait(false));

    public override void Flush() => throw new NotSupportedException();

    public override long Seek(
        long offset,
        SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(
        byte[] buffer,
        int offset,
        int count) => throw new NotSupportedException();

    // Request one extra byte only after reaching the limit, so a request ending exactly here is accepted.
    private int ReadSize(int requested) => (int)Math.Min(requested, Math.Max(_remaining, 1));

    private int Count(int read)
    {
        if (read > _remaining)
        {
            throw new MultipartUploadException(MultipartUploadError.RequestTooLarge, "The request is too large.");
        }

        _remaining -= read;
        return read;
    }
}
