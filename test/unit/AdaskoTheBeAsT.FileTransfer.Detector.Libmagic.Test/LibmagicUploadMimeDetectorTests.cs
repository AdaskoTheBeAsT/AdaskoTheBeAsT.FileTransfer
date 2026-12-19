using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Detector.Libmagic.Test;

public sealed class LibmagicUploadMimeDetectorTests
{
    [Fact]
    public async Task IdentifiesPdfFromTheCurrentPositionWithoutReadingPastTheInspectionLimit()
    {
        var content = "skip%PDF-1.7\nrest of the stream"u8.ToArray();
        using var source = new MemoryStream(content) { Position = 4 };
        var detector = new LibmagicUploadMimeDetector(new() { InspectionBytes = 9 });

        var detected = await detector.DetectAsync(source, TestContext.Current.CancellationToken);

        detected.Should().Be("application/pdf");
        source.Position.Should().Be(13);
        source.CanRead.Should().BeTrue();
        detector.Detect(content[4..], content.Length - 4).Should().Be("application/pdf");
    }

    [Fact]
    public async Task DetectsAShortStreamAndHonorsCancellationBeforeReading()
    {
        using var source = new MemoryStream("A plain text file.\n"u8.ToArray());
        var detector = new LibmagicUploadMimeDetector(new());
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        Func<Task> detect = () => detector.DetectAsync(source, canceled.Token).AsTask();

        await detect.Should().ThrowAsync<OperationCanceledException>();
        source.Position.Should().Be(0);
        (await detector.DetectAsync(source, TestContext.Current.CancellationToken)).Should().Be("text/plain");
        (await detector.DetectAsync(source, TestContext.Current.CancellationToken)).Should().BeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1024 * 1024 + 1)]
    public void RejectsInspectionLimitsOutsideTheSupportedRange(int inspectionBytes)
    {
        Action create = () => _ = new LibmagicUploadMimeDetector(new() { InspectionBytes = inspectionBytes });
        create.Should().ThrowExactly<ArgumentOutOfRangeException>().WithParameterName("options.InspectionBytes");
    }

    [Fact]
    public async Task UseLibmagicMimeDetectorWiresDetectorIntoResolvedPipeline()
    {
        var stagingRoot = Path.Combine(Path.GetTempPath(), $"filetransfer-mime-{Guid.NewGuid():N}");
        try
        {
            var services = new ServiceCollection();
            services.AddFileTransfer(ft => ft.AddPipeline(
                "docs",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = stagingRoot })
                    .AllowMimeTypes("application/pdf")
                    .UseLibmagicMimeDetector(new LibmagicUploadMimeDetectorOptions { InspectionBytes = 4096 })
                    .UseScanner(_ => new StubScanner())));

            using var provider = services.BuildServiceProvider(validateScopes: true);
            var pipeline = provider.GetRequiredKeyedService<UploadPipeline>("docs");
            var storage = new StubStorage();
            var result = await pipeline.RunAsync(
                async (
                    workspace,
                    token) =>
                {
                    var (_, output) = workspace.CreateFile(new IncomingUpload("file", "claim.txt"));
                    await using (output)
                    {
                        await output.WriteAsync("%PDF-1.7\n"u8.ToArray(), token);
                    }

                    return [];
                },
                storage,
                new UploadLimits(),
                cancellationToken: TestContext.Current.CancellationToken);

            var validated = result.Files.Should().ContainSingle().Which.File;
            validated.MimeType.Should().Be("application/pdf");
            validated.Extension.Should().Be(".pdf");
            validated.ExtensionMatchesMimeType.Should().BeFalse();

            var directMatch =
                new LibmagicUploadMimeDetector(new()).DetectResult("%PDF-1.7\n"u8.ToArray(), 9, "doc.pdf");
            directMatch.MimeType.Should().Be("application/pdf");
            directMatch.Extension.Should().Be(".pdf");
            directMatch.ExtensionMatchesMimeType.Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(stagingRoot))
            {
                Directory.Delete(stagingRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DetectResultHandlesEmptyInputsAndUnmappedLibmagicMimeTypesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var detector = new LibmagicUploadMimeDetector(new());

        var emptyBufferResult = detector.DetectResult([], 0, "empty.txt");
        emptyBufferResult.MimeType.Should().BeNull();
        emptyBufferResult.Extension.Should().BeNull();
        emptyBufferResult.ExtensionMatchesMimeType.Should().BeFalse();

        using var emptyStream = new MemoryStream();
        var emptyStreamResult = await detector.DetectResultAsync(emptyStream, "empty.txt", ct);
        emptyStreamResult.MimeType.Should().BeNull();
        emptyStreamResult.Extension.Should().BeNull();
        emptyStreamResult.ExtensionMatchesMimeType.Should().BeFalse();

        var cSource = "#include <stdio.h>\nint main(void) { return 0; }\n"u8.ToArray();
        var cResult = detector.DetectResult(cSource, cSource.Length, "main.c");
        cResult.MimeType.Should().NotBeNullOrWhiteSpace();

        var shellScript = "#!/bin/sh\necho hello\n"u8.ToArray();
        var shResult = detector.DetectResult(shellScript, shellScript.Length, "run.sh");
        shResult.MimeType.Should().NotBeNullOrWhiteSpace();
    }

    private sealed class StubScanner : IUploadScanner
    {
        public long MaximumFileBytes => 1024;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(ScanVerdict.Clean);
    }

    private sealed class StubStorage : IUploadStorage
    {
        public Task<StorageReceipt> StoreAsync(
            ValidatedUpload file,
            Stream source,
            CancellationToken cancellationToken) =>
            Task.FromResult(new StorageReceipt(file.Key));

        public Task DeleteAsync(
            StorageReceipt receipt,
            CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
