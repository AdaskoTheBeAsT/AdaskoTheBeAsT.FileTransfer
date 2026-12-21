using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using AdaskoTheBeAsT.FileTransfer.Internal;

namespace AdaskoTheBeAsT.FileTransfer.Detector.FileSignatures.Test;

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
    public async Task BoundedSeekableSubStreamCoversAsyncReadsSeekingAndPositionSyncAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var data = Encoding.UTF8.GetBytes("xx0123456789yy");
        using var inner = new MemoryStream(data, writable: false);
        using var sub = new BoundedSeekableSubStream(inner, origin: 2, length: 10, maxReadBytes: 9);

        // Exercise synchronous byte[] Read, ReadByte, and Position setter.
        var syncBuf = new byte[4];
        inner.Position = 0;
        sub.Read(syncBuf, 0, 2).Should().Be(2);
        Encoding.UTF8.GetString(syncBuf, 0, 2).Should().Be("01");
        sub.ReadByte().Should().Be((byte)'2');
        sub.Position = 0;

        // Move inner stream externally so SyncInnerPosition must re-seek before reading.
        inner.Position = 0;
        var buf = new byte[4];
#pragma warning disable CA1835
        (await sub.ReadAsync(buf, 0, 2, ct)).Should().Be(2);
#pragma warning restore CA1835
        Encoding.UTF8.GetString(buf, 0, 2).Should().Be("01");

        // Move inner again and use Memory<byte> ReadAsync.
        inner.Position = 12;
        (await sub.ReadAsync(buf.AsMemory(0, 2), ct)).Should().Be(2);
        Encoding.UTF8.GetString(buf, 0, 2).Should().Be("23");

        // Empty buffer returns 0.
        (await sub.ReadAsync(Memory<byte>.Empty, ct)).Should().Be(0);

        // Seek via Current and End, then exhaust maxReadBytes (2 left).
        sub.Seek(0, SeekOrigin.Current).Should().Be(4);
        sub.Seek(-2, SeekOrigin.End).Should().Be(8);
        (await sub.ReadAsync(buf.AsMemory(0, 4), ct)).Should().Be(2);
        Encoding.UTF8.GetString(buf, 0, 2).Should().Be("89");

        // Exhausted cap and past-end return 0.
        (await sub.ReadAsync(buf.AsMemory(0, 2), ct)).Should().Be(0);

        // Canceled token throws OperationCanceledException.
        using var canceledCts = new CancellationTokenSource();
        await canceledCts.CancelAsync();
        Func<Task> canceledRead = () => sub.ReadAsync(buf.AsMemory(0, 1), canceledCts.Token).AsTask();
        await canceledRead.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task FileSignaturesDetectorCoversZeroReadZipProbeDuplicateContentTypesAndDecompressedSizeMismatchAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var detector = new FileSignaturesUploadMimeDetector(
            new FileSignaturesUploadMimeDetectorOptions { MaxOfficeOpenXmlManifestBytes = 128 });

        // 1. Seekable stream reporting Length=16 but returning 0 bytes hits HasZipHeader EOF branch.
        using (var zeroStream = new ZeroReadSeekableStream())
        {
            (await detector.DetectAsync(zeroStream, ct)).Should().BeNull();
        }

        // 2. ZIP archive containing duplicate [Content_Types].xml entries falls back to non-OOXML (application/zip).
        using (var dupZip = new MemoryStream())
        {
            using (var archive = new ZipArchive(dupZip, ZipArchiveMode.Create, leaveOpen: true))
            {
                WriteEntry(archive, "[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>");
                WriteEntry(archive, "/[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>");
            }

            dupZip.Position = 0;
            (await detector.DetectAsync(dupZip, ct)).Should().Be("application/zip");
        }

        // 3. ZIP whose [Content_Types].xml header lies about uncompressed length (<= 128) while decompressing to > 128 bytes.
        var forgedZipBytes = BuildZipWithForgedUncompressedLength(actualUncompressedBytes: 512, forgedHeaderLength: 32);
        using (var forgedZip = new MemoryStream(forgedZipBytes, writable: false))
        {
            (await detector.DetectAsync(forgedZip, ct)).Should().Be("application/zip");
        }
    }

    private static void WriteEntry(
        ZipArchive archive,
        string name,
        string content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(content);
    }

    private static byte[] BuildZipWithForgedUncompressedLength(
        int actualUncompressedBytes,
        uint forgedHeaderLength)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var padding = new string('a', actualUncompressedBytes);
            var xml = $"<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><!--{padding}--></Types>";
            WriteEntry(archive, "[Content_Types].xml", xml);
        }

        var bytes = ms.ToArray();

        // Patch local file header uncompressed size (signature PK\x03\x04, field at offset +22).
        for (var i = 0; i <= bytes.Length - 26; i++)
        {
            if (bytes[i] == 0x50 && bytes[i + 1] == 0x4B && bytes[i + 2] == 0x03 && bytes[i + 3] == 0x04)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i + 22, 4), forgedHeaderLength);
            }
            else if (bytes[i] == 0x50 && bytes[i + 1] == 0x4B && bytes[i + 2] == 0x01 && bytes[i + 3] == 0x02)
            {
                // Patch central directory header uncompressed size (signature PK\x01\x02, field at offset +24).
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i + 24, 4), forgedHeaderLength);
            }
        }

        return bytes;
    }
}
