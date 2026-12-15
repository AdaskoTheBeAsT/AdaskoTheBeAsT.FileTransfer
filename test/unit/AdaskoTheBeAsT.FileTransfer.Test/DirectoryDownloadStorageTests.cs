namespace AdaskoTheBeAsT.FileTransfer.Test;

public sealed class DirectoryDownloadStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "downloads-storage-" + Guid.NewGuid().ToString("N"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task StreamsFullFileRangesProgressAndMapsErrors()
    {
        var upload = new DirectoryUploadStorage(_root);
        var download = new DirectoryDownloadStorage(_root);

        var content = new byte[200 * 1024];
        Random.Shared.NextBytes(content);
        var key = Guid.NewGuid().ToString("N");
        using var src = new MemoryStream(content);
        var receipt = await upload.StoreAsync(
            new ValidatedUpload(
                key,
                new IncomingUpload("files", "sample.bin"),
                "application/octet-stream",
                content.Length),
            src,
            Token);

        await using (var full = await download.OpenReadAsync(receipt, cancellationToken: Token))
        {
            full.Length.Should().Be(content.Length);
            full.SupportsRange.Should().BeTrue();
            full.IsPartial.Should().BeFalse();
            full.ContentRange.Should().BeNull();
            full.Version.Should().NotBeNullOrWhiteSpace();
            full.LastModified.Should().NotBeNull();

            using var dest = new MemoryStream();
            await full.Content.CopyToAsync(dest, Token);
            dest.ToArray().Should().Equal(content);
        }

        // Open-ended and bounded byte ranges
        await using (var bounded = await download.OpenReadAsync(
                         receipt,
                         new DownloadRange(1024, 2047),
                         cancellationToken: Token))
        {
            bounded.IsPartial.Should().BeTrue();
            bounded.Length.Should().Be(1024);
            bounded.ContentRange.Should().Be(new DownloadContentRange(1024, 2047, content.Length));
            using var dest = new MemoryStream();
            await bounded.Content.CopyToAsync(dest, Token);
            dest.ToArray().Should().Equal(content[1024..2048]);
        }

        await using (var tail = await download.OpenReadAsync(
                         receipt,
                         new DownloadRange(content.Length - 100),
                         cancellationToken: Token))
        {
            tail.IsPartial.Should().BeTrue();
            tail.Length.Should().Be(100);
            tail.ContentRange.Should().Be(
                new DownloadContentRange(content.Length - 100, content.Length - 1, content.Length));
            using var dest = new MemoryStream();
            await tail.Content.CopyToAsync(dest, Token);
            dest.ToArray().Should().Equal(content[^100..]);
        }

        // DownloadToAsync with progress reporting
        var progress = new RecordingProgress();
        using var streamed = new MemoryStream();
        var meta = await download.DownloadToAsync(receipt.Id, streamed, progress: progress, cancellationToken: Token);
        meta.BytesCopied.Should().Be(content.Length);
        meta.Length.Should().Be(content.Length);
        meta.SupportsRange.Should().BeTrue();
        progress.Counts.Should().Contain(c => c > 0 && c < content.Length);
        progress.Counts[^1].Should().Be(content.Length);
        streamed.ToArray().Should().Equal(content);

        // ETag match succeeds; mismatch throws PreconditionFailed
        string version;
        await using (var probe = await download.OpenReadAsync(receipt.Id, cancellationToken: Token))
        {
            version = probe.Version!;
        }

        await using (var matched = await download.OpenReadAsync(receipt.Id, ifMatch: version, cancellationToken: Token))
        {
            matched.Length.Should().Be(content.Length);
        }

        var mismatched = () => download.OpenReadAsync(receipt.Id, ifMatch: "\"stale\"", cancellationToken: Token);
        (await mismatched.Should().ThrowAsync<DownloadFailedException>()).Which.Error.Should()
            .Be(DownloadError.PreconditionFailed);

        // Missing file -> NotFound
        var missing = () => download.OpenReadAsync(Guid.NewGuid().ToString("N"), cancellationToken: Token);
        (await missing.Should().ThrowAsync<DownloadFailedException>()).Which.Error.Should().Be(DownloadError.NotFound);

        // Range past EOF -> RangeNotSatisfiable with TotalLength
        var outOfRange = () => download.OpenReadAsync(
            receipt.Id,
            new DownloadRange(content.Length),
            cancellationToken: Token);
        var rangeEx = (await outOfRange.Should().ThrowAsync<DownloadFailedException>()).Which;
        rangeEx.Error.Should().Be(DownloadError.RangeNotSatisfiable);
        rangeEx.TotalLength.Should().Be(content.Length);

        // Path traversal rejected
        var traversal = () => download.OpenReadAsync("../etc/passwd", cancellationToken: Token);
        await traversal.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task DownloadContractsValidateInputsAndDisposeSafelyOnce()
    {
        Action negativeFrom = () => new DownloadRange(-1).Validate();
        negativeFrom.Should().Throw<ArgumentOutOfRangeException>();

        Action reversed = () => new DownloadRange(10, 5).Validate();
        reversed.Should().Throw<ArgumentOutOfRangeException>();

        Action headerInjection = () => new DownloadRequest("abc", IfMatch: "\"v1\"\r\nX-Evil: 1").Validate();
        headerInjection.Should().Throw<ArgumentException>();

        var disposeCalls = 0;
        var result = new DownloadResult(
            new MemoryStream([1, 2, 3]),
            new DownloadResultOptions
            {
                Length = 3,
                DisposeAsync = () =>
                {
                    Interlocked.Increment(ref disposeCalls);
                    return ValueTask.CompletedTask;
                },
            });

        await result.DisposeAsync();
        await result.DisposeAsync();
        result.Dispose();
        disposeCalls.Should().Be(1);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class RecordingProgress : IProgress<long>
    {
        public List<long> Counts { get; } = [];
        public void Report(long value) => Counts.Add(value);
    }
}
