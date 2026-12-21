namespace AdaskoTheBeAsT.FileTransfer.Detector.FileSignatures.Test;

internal sealed class ZeroReadSeekableStream : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => 16;
    public override long Position { get; set; }

    public override void Flush()
    {
    }

    public override int Read(
        byte[] buffer,
        int offset,
        int count) => 0;

    public override int Read(Span<byte> buffer) => 0;

    public override long Seek(
        long offset,
        SeekOrigin origin) => Position = offset;

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(
        byte[] buffer,
        int offset,
        int count) => throw new NotSupportedException();
}
