namespace AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes.Test;

internal sealed class ThrowingSeekableStream(Func<Exception> exceptionFactory) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => 64;
    public override long Position { get; set; }

    public override void Flush()
    {
    }

    public override int Read(
        byte[] buffer,
        int offset,
        int count) => throw exceptionFactory();

    public override int Read(Span<byte> buffer) => throw exceptionFactory();

    public override long Seek(
        long offset,
        SeekOrigin origin) => Position = offset;

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(
        byte[] buffer,
        int offset,
        int count) => throw new NotSupportedException();
}
