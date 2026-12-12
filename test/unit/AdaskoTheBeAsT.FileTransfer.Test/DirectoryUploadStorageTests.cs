namespace AdaskoTheBeAsT.FileTransfer.Test;

public sealed class DirectoryUploadStorageTests
{
    private static readonly ValidatedUpload File = new(
        "8b586bd19f5d4d9d9d5d4fbc6e3f00ca",
        new IncomingUpload("files", "../do-not-use-this-name"),
        "text/plain",
        3);

    [Fact]
    public async Task DirectoryReportsBytesDuringCopy()
    {
        var root = Path.Combine(Path.GetTempPath(), "uploads-storage-" + Guid.NewGuid().ToString("N"));
        var backend = new DirectoryUploadStorage(root);
        var content = new byte[256 * 1024];
        content[^1] = 47;
        using var stream = new MemoryStream(content);
        var progress = new RecordingProgress();
        var token = TestContext.Current.CancellationToken;
        try
        {
            var receipt = await backend.StoreAsync(File with { Length = content.Length }, stream, progress, token);
            progress.Counts.Should().Contain(count => count > 0 && count < content.Length);
            progress.Counts[^1].Should().Be(content.Length);
            (await System.IO.File.ReadAllBytesAsync(Path.Combine(root, receipt.Id), token)).Should().Equal(content);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private sealed class RecordingProgress : IProgress<long>
    {
        public List<long> Counts { get; } = [];
        public void Report(long value) => Counts.Add(value);
    }
}
