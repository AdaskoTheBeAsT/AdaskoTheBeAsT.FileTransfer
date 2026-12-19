namespace AdaskoTheBeAsT.FileTransfer.Test;

internal sealed class ThrowOnSetPositionStream : Stream
{
    private long _position;

    public bool ThrowOnPositionSet { get; set; }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => 4;

    public override long Position
    {
        get => _position;
        set
        {
            if (ThrowOnPositionSet)
            {
                throw new ObjectDisposedException(nameof(ThrowOnSetPositionStream));
            }

            _position = value;
        }
    }

    public override void Flush()
    {
    }

    public override int Read(
        byte[] buffer,
        int offset,
        int count) => 0;

    public override long Seek(
        long offset,
        SeekOrigin origin) => _position = offset;

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(
        byte[] buffer,
        int offset,
        int count) => throw new NotSupportedException();
}
