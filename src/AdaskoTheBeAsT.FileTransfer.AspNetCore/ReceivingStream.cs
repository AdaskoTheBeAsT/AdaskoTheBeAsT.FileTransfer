using System.Diagnostics;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

/// <summary>Counts request bytes before a parser buffers or stages any files. Does not own the underlying stream.</summary>
public sealed class ReceivingStream : Stream
{
    private readonly Stream _inner;
    private readonly long? _contentLength;
    private readonly IUploadProgress _progress;
    private long _read;
    private long _lastReport;
    private int _lastPercentage;

    public ReceivingStream(
        Stream inner,
        long? contentLength,
        IUploadProgress progress)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(progress);
        _inner = inner;
        _contentLength = contentLength;
        _progress = progress;
    }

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

    public override int Read(Span<byte> buffer)
    {
        var count = _inner.Read(buffer);
        _read += count;
        return count;
    }

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        var count = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        _read += count;
        if (count > 0 && (_contentLength is null || _read < _contentLength)
                      && (_lastReport == 0 || Stopwatch.GetElapsedTime(_lastReport) >= TimeSpan.FromMilliseconds(250)))
        {
            var update = new UploadProgress(UploadStage.Receiving, Bytes: _read, TotalBytes: _contentLength);
            var percentage = update.Percentage;
            if (percentage is null || percentage > _lastPercentage)
            {
                _lastPercentage = percentage ?? 0;
                _lastReport = Stopwatch.GetTimestamp();
                await UploadPipeline.ReportAsync(_progress, update, cancellationToken).ConfigureAwait(false);
            }
        }

        return count;
    }

    public ValueTask CompleteAsync(CancellationToken token) =>
        UploadPipeline.ReportAsync(
            _progress,
            new(UploadStage.Receiving, Bytes: _read, TotalBytes: _contentLength ?? _read),
            token);

    public override void Flush() => throw new NotSupportedException();

    public override long Seek(
        long offset,
        SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(
        byte[] buffer,
        int offset,
        int count) => throw new NotSupportedException();
}
