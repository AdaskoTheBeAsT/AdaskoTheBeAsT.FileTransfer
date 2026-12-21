using System.Text;
using AdaskoTheBeAsT.FileTransfer.Internal;

namespace AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes.Test;

public sealed class BoundedSeekableSubStreamTests
{
    [Fact]
    public void BoundedSeekableSubStreamCoversGuardsPropertiesFlushAndUnsupportedOps()
    {
        using (var nonSeekable = new NonSeekableSubStreamStub())
        {
            Action badStream = () => _ = new BoundedSeekableSubStream(nonSeekable, 0, 4, 4);
            badStream.Should().ThrowExactly<ArgumentException>();
        }

        var data = Encoding.UTF8.GetBytes("xx0123456789yy");
        using var inner = new MemoryStream(data, writable: false);
        using var sub = new BoundedSeekableSubStream(inner, origin: 2, length: 10, maxReadBytes: 6);

        sub.CanRead.Should().BeTrue();
        sub.CanSeek.Should().BeTrue();
        sub.CanWrite.Should().BeFalse();
        sub.Length.Should().Be(10);
        sub.Flush();

        Action setLength = () => sub.SetLength(5);
        setLength.Should().ThrowExactly<NotSupportedException>();
        Action write = () => sub.Write(new byte[1], 0, 1);
        write.Should().ThrowExactly<NotSupportedException>();
        Action seekBeforeStart = () => sub.Seek(-1, SeekOrigin.Begin);
        seekBeforeStart.Should().ThrowExactly<IOException>();
        Action invalidOrigin = () => sub.Seek(0, (SeekOrigin)99);
        invalidOrigin.Should().ThrowExactly<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task BoundedSeekableSubStreamCoversSyncAndAsyncReadsSeekingAndPositionSyncAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var data = Encoding.UTF8.GetBytes("xx0123456789yy");
        using var inner = new MemoryStream(data, writable: false);
        using var sub = new BoundedSeekableSubStream(inner, origin: 2, length: 10, maxReadBytes: 9);

        var syncBuf = new byte[4];
        inner.Position = 0;
        sub.Read(syncBuf, 0, 2).Should().Be(2);
        Encoding.UTF8.GetString(syncBuf, 0, 2).Should().Be("01");
        sub.ReadByte().Should().Be((byte)'2');
        sub.Position = 0;

        inner.Position = 0;
        var buf = new byte[4];
#pragma warning disable CA1835
        (await sub.ReadAsync(buf, 0, 2, ct)).Should().Be(2);
#pragma warning restore CA1835
        Encoding.UTF8.GetString(buf, 0, 2).Should().Be("01");

        inner.Position = 12;
        (await sub.ReadAsync(buf.AsMemory(0, 2), ct)).Should().Be(2);
        Encoding.UTF8.GetString(buf, 0, 2).Should().Be("23");

        (await sub.ReadAsync(Memory<byte>.Empty, ct)).Should().Be(0);

        sub.Seek(0, SeekOrigin.Current).Should().Be(4);
        sub.Seek(-2, SeekOrigin.End).Should().Be(8);
        (await sub.ReadAsync(buf.AsMemory(0, 4), ct)).Should().Be(2);
        Encoding.UTF8.GetString(buf, 0, 2).Should().Be("89");

        (await sub.ReadAsync(buf.AsMemory(0, 2), ct)).Should().Be(0);
        sub.ReadByte().Should().Be(-1);

        using var canceledCts = new CancellationTokenSource();
        await canceledCts.CancelAsync();
        Func<Task> canceledRead = () => sub.ReadAsync(buf.AsMemory(0, 1), canceledCts.Token).AsTask();
        await canceledRead.Should().ThrowAsync<OperationCanceledException>();
    }
}
