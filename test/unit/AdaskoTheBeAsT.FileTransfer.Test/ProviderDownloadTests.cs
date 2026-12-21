using System.Net;
using System.Net.Http.Headers;
using System.Text;
using AdaskoTheBeAsT.FileTransfer.Internal;

namespace AdaskoTheBeAsT.FileTransfer.Test;

public sealed class ProviderDownloadTests
{
    [Fact]
    public void ApplyRangeAndIfMatchAppliesOnlyConfiguredHeaders()
    {
        using var emptyReq = new HttpRequestMessage(HttpMethod.Get, "https://example.test/file");
        ProviderDownload.ApplyRangeAndIfMatch(emptyReq, new DownloadRequest("key-1"));
        emptyReq.Headers.Range.Should().BeNull();
        emptyReq.Headers.Contains("If-Match").Should().BeFalse();

        using var fullReq = new HttpRequestMessage(HttpMethod.Get, "https://example.test/file");
        ProviderDownload.ApplyRangeAndIfMatch(
            fullReq,
            new DownloadRequest("key-1", new DownloadRange(10, 25), "\"etag-1\""));
        fullReq.Headers.Range.Should().NotBeNull();
        fullReq.Headers.Range.Ranges.Should().ContainSingle().Which.Should().BeEquivalentTo(new RangeItemHeaderValue(10, 25));
        fullReq.Headers.GetValues("If-Match").Should().ContainSingle().Which.Should().Be("\"etag-1\"");
    }

    [Fact]
    public void ApplyRangeHandlesNullAndPresentRanges()
    {
        using var nullReq = new HttpRequestMessage(HttpMethod.Get, "https://example.test/file");
        ProviderDownload.ApplyRange(nullReq, range: null);
        nullReq.Headers.Range.Should().BeNull();

        using var rangeReq = new HttpRequestMessage(HttpMethod.Get, "https://example.test/file");
        ProviderDownload.ApplyRange(rangeReq, new DownloadRange(5, null));
        rangeReq.Headers.Range.Should().NotBeNull();
        rangeReq.Headers.Range.Ranges.Should().ContainSingle().Which.Should().BeEquivalentTo(new RangeItemHeaderValue(5, null));
    }

    [Fact]
    public void ParseContentRangeHandlesHeaderAndStringEdgeCases()
    {
        ProviderDownload.ParseContentRange((ContentRangeHeaderValue?)null).Should().BeNull();
        ProviderDownload.ParseContentRange(new ContentRangeHeaderValue(0, 4, 10) { Unit = "items" }).Should().BeNull();
        ProviderDownload.ParseContentRange(new ContentRangeHeaderValue(10)).Should().BeNull();
        ProviderDownload.ParseContentRange(new ContentRangeHeaderValue(0, 4)).Should().BeNull();

        var parsedHeader = ProviderDownload.ParseContentRange(new ContentRangeHeaderValue(2, 6, 12));
        parsedHeader.Should().Be(new DownloadContentRange(2, 6, 12));

        ProviderDownload.ParseContentRange((string?)null).Should().BeNull();
        ProviderDownload.ParseContentRange("   ").Should().BeNull();
        ProviderDownload.ParseContentRange("invalid-header").Should().BeNull();
        ProviderDownload.ParseContentRange("bytes */10").Should().BeNull();
        ProviderDownload.ParseContentRange("bytes 1-3/10").Should().Be(new DownloadContentRange(1, 3, 10));
    }

    [Fact]
    public async Task FromHttpResponseMapsStatusCodesAndHeadersAsync()
    {
        var ct = TestContext.Current.CancellationToken;

        using var notFound = new HttpResponseMessage(HttpStatusCode.NotFound);
        Func<Task> act404 = () => ProviderDownload.FromHttpResponseAsync(notFound, null, true, ct);
        (await act404.Should().ThrowExactlyAsync<DownloadFailedException>())
            .Which.Error.Should().Be(DownloadError.NotFound);

        using var precond = new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
        Func<Task> act412 = () => ProviderDownload.FromHttpResponseAsync(precond, null, true, ct);
        (await act412.Should().ThrowExactlyAsync<DownloadFailedException>())
            .Which.Error.Should().Be(DownloadError.PreconditionFailed);

        using var rangeErr = new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            Content = new ByteArrayContent([]),
        };
        rangeErr.Content.Headers.ContentRange = new ContentRangeHeaderValue(99);
        Func<Task> act416 = () => ProviderDownload.FromHttpResponseAsync(rangeErr, new DownloadRange(100), true, ct);
        var ex416 = (await act416.Should().ThrowExactlyAsync<DownloadFailedException>()).Which;
        ex416.Error.Should().Be(DownloadError.RangeNotSatisfiable);
        ex416.TotalLength.Should().Be(99);

        using var unsupportedRange = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([1, 2, 3]),
        };
        Func<Task> actUnsupported = () => ProviderDownload.FromHttpResponseAsync(unsupportedRange, new DownloadRange(0, 1), true, ct);
        (await actUnsupported.Should().ThrowExactlyAsync<DownloadFailedException>())
            .Which.Error.Should().Be(DownloadError.UnsupportedRange);

        using var serverErrOnRange = new HttpResponseMessage(HttpStatusCode.InternalServerError);
        Func<Task> act500Range = () => ProviderDownload.FromHttpResponseAsync(serverErrOnRange, new DownloadRange(0, 1), true, ct);
        await act500Range.Should().ThrowExactlyAsync<HttpRequestException>();

        using var serverErr = new HttpResponseMessage(HttpStatusCode.InternalServerError);
        Func<Task> act500 = () => ProviderDownload.FromHttpResponseAsync(serverErr, null, true, ct);
        await act500.Should().ThrowExactlyAsync<HttpRequestException>();

        using var partial = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes("bcd")),
        };
        partial.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
        partial.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        partial.Content.Headers.ContentRange = new ContentRangeHeaderValue(1, 3, 10);
        await using (var result = await ProviderDownload.FromHttpResponseAsync(partial, new DownloadRange(1, 3), true, ct))
        {
            result.ContentRange.Should().Be(new DownloadContentRange(1, 3, 10));
            result.Length.Should().Be(3);
            result.ContentType.Should().Be("text/plain");
            result.Version.Should().Be("\"v1\"");
        }
    }

    [Fact]
    public void BoundedReadStreamCoversSyncReadsPropertiesUnsupportedOperationsAndDisposal()
    {
        var data = Encoding.UTF8.GetBytes("0123456789");

        using (var ms = new MemoryStream(data))
        {
            Action negative = () => _ = new BoundedReadStream(ms, -1);
            negative.Should().ThrowExactly<ArgumentOutOfRangeException>();
        }

        using (var ms = new MemoryStream(data))
        using (var bounded = new BoundedReadStream(ms, remaining: 4, leaveOpen: true))
        {
            bounded.CanRead.Should().BeTrue();
            bounded.CanSeek.Should().BeFalse();
            bounded.CanWrite.Should().BeFalse();
            Action getLength = () => _ = bounded.Length;
            getLength.Should().ThrowExactly<NotSupportedException>();
            Action getPos = () => _ = bounded.Position;
            getPos.Should().ThrowExactly<NotSupportedException>();
            Action setPos = () => bounded.Position = 0;
            setPos.Should().ThrowExactly<NotSupportedException>();
            Action flush = bounded.Flush;
            flush.Should().ThrowExactly<NotSupportedException>();
            Action seek = () => bounded.Seek(0, SeekOrigin.Begin);
            seek.Should().ThrowExactly<NotSupportedException>();
            Action setLength = () => bounded.SetLength(1);
            setLength.Should().ThrowExactly<NotSupportedException>();
            Action write = () => bounded.Write(new byte[1], 0, 1);
            write.Should().ThrowExactly<NotSupportedException>();

            var buf = new byte[4];
            bounded.Read(buf, 0, 0).Should().Be(0);
            bounded.Read(buf, 0, 2).Should().Be(2);
            Encoding.UTF8.GetString(buf, 0, 2).Should().Be("01");

            bounded.Read(Span<byte>.Empty).Should().Be(0);
            bounded.Read(buf.AsSpan(0, 2)).Should().Be(2);
            Encoding.UTF8.GetString(buf, 0, 2).Should().Be("23");

            bounded.Read(buf, 0, 4).Should().Be(0);
            bounded.Read(buf.AsSpan()).Should().Be(0);
        }

        var syncInner = new MemoryStream(data);
        using (var keepOpen = new BoundedReadStream(syncInner, 2, leaveOpen: true))
        {
            keepOpen.Read(new byte[1].AsSpan()).Should().Be(1);
        }

        syncInner.CanRead.Should().BeTrue();
        using (var closeOnDispose = new BoundedReadStream(syncInner, 2, leaveOpen: false))
        {
            closeOnDispose.Read(new byte[1].AsSpan()).Should().Be(1);
        }

        syncInner.CanRead.Should().BeFalse();
    }

    [Fact]
    public async Task BoundedReadStreamCoversAsyncReadsAndDisposalAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var data = Encoding.UTF8.GetBytes("0123456789");

        using (var ms = new MemoryStream(data))
        using (var bounded = new BoundedReadStream(ms, remaining: 3, leaveOpen: true))
        {
            var buf = new byte[4];
            (await bounded.ReadAsync(Memory<byte>.Empty, ct)).Should().Be(0);
#pragma warning disable CA1835
            (await bounded.ReadAsync(buf, 0, 2, ct)).Should().Be(2);
#pragma warning restore CA1835
            Encoding.UTF8.GetString(buf, 0, 2).Should().Be("01");

            (await bounded.ReadAsync(buf.AsMemory(0, 4), ct)).Should().Be(1);
            Encoding.UTF8.GetString(buf, 0, 1).Should().Be("2");

            (await bounded.ReadAsync(buf.AsMemory(), ct)).Should().Be(0);
        }

        var asyncInner = new MemoryStream(data);
        await using (var closeOnAsyncDispose = new BoundedReadStream(asyncInner, 2, leaveOpen: false))
        {
            var asyncBuf = new byte[2];
            (await closeOnAsyncDispose.ReadAsync(asyncBuf.AsMemory(), ct)).Should().Be(2);
        }

        asyncInner.CanRead.Should().BeFalse();
    }
}
