namespace AdaskoTheBeAsT.FileTransfer.Internal;

/// <summary>
/// Read-only seekable view over a slice of a caller-owned seekable stream that enforces a strict total-read byte cap
/// without closing the underlying stream.
/// </summary>
internal sealed class BoundedSeekableSubStream : Stream
{
    private readonly Stream _inner;
    private readonly long _origin;
    private readonly long _length;
    private long _position;
    private long _remainingReadBytes;

    public BoundedSeekableSubStream(
        Stream inner,
        long origin,
        long length,
        long maxReadBytes)
    {
        ArgumentNullException.ThrowIfNull(inner);
        if (!inner.CanSeek || !inner.CanRead)
        {
            throw new ArgumentException("Expected a readable, seekable stream.", nameof(inner));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(origin);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxReadBytes);
        _inner = inner;
        _origin = origin;
        _length = length;
        _remainingReadBytes = maxReadBytes;
    }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override int Read(
        byte[] buffer,
        int offset,
        int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty || _remainingReadBytes <= 0 || _position >= _length)
        {
            return 0;
        }

        var toRead = (int)Math.Min(buffer.Length, Math.Min(_remainingReadBytes, _length - _position));
        SyncInnerPosition();
        var read = _inner.Read(buffer[..toRead]);
        _position += read;
        _remainingReadBytes -= read;
        return read;
    }

    public override int ReadByte()
    {
        Span<byte> single = stackalloc byte[1];
        return Read(single) == 1 ? single[0] : -1;
    }

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.IsEmpty || _remainingReadBytes <= 0 || _position >= _length)
        {
            return ValueTask.FromResult(0);
        }

        var toRead = (int)Math.Min(buffer.Length, Math.Min(_remainingReadBytes, _length - _position));
        SyncInnerPosition();
        return ReadCoreAsync(buffer[..toRead], cancellationToken);
    }

    public override long Seek(
        long offset,
        SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (target < 0)
        {
            throw new IOException("An attempt was made to move the position before the beginning of the stream.");
        }

        _position = target;
        var innerTarget = _origin + Math.Min(_position, _length);
        if (_inner.Position != innerTarget)
        {
            _inner.Seek(innerTarget, SeekOrigin.Begin);
        }

        return _position;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(
        byte[] buffer,
        int offset,
        int count) => throw new NotSupportedException();

    private void SyncInnerPosition()
    {
        var expected = _origin + _position;
        if (_inner.Position != expected)
        {
            _inner.Seek(expected, SeekOrigin.Begin);
        }
    }

    private async ValueTask<int> ReadCoreAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken)
    {
        var read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        _position += read;
        _remainingReadBytes -= read;
        return read;
    }
}
