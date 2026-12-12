using System.IO.Compression;
using System.Text;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using FileSignatures;
using FileSignatures.Formats;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Detector.FileSignatures.Test;

public sealed class FileSignaturesUploadMimeDetectorTests
{
    private static readonly byte[] ValidPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [Fact]
    public async Task IdentifiesPdfAndPngFromNonZeroPositionAndRestoresPosition()
    {
        var content = "skip%PDF-1.7\nrest of the stream"u8.ToArray();
        using var source = new MemoryStream(content) { Position = 4 };
        var detector = new FileSignaturesUploadMimeDetector(new() { InspectionBytes = 64 });

        var detected = await detector.DetectAsync(source, TestContext.Current.CancellationToken);

        detected.Should().Be("application/pdf");
        source.Position.Should().Be(4);
        source.CanRead.Should().BeTrue();
        detector.Detect(content[4..], content.Length - 4).Should().Be("application/pdf");
        detector.Detect(ValidPng, ValidPng.Length).Should().Be("image/png");
    }

    [Fact]
    public async Task DetectsNonSeekableStreamReturnsNullForUnknownOrEmptyAndHonorsCancellation()
    {
        var detector = new FileSignaturesUploadMimeDetector();
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        using var pdfSeekable = new MemoryStream("%PDF-1.7\n"u8.ToArray());
        Func<Task> detectCanceled = () => detector.DetectAsync(pdfSeekable, canceled.Token).AsTask();
        await detectCanceled.Should().ThrowAsync<OperationCanceledException>();
        pdfSeekable.Position.Should().Be(0);

        using var nonSeekable = new NonSeekableMemoryStream(ValidPng);
        (await detector.DetectAsync(nonSeekable, TestContext.Current.CancellationToken)).Should().Be("image/png");

        using var plainText = new MemoryStream("A plain text file.\n"u8.ToArray());
        (await detector.DetectAsync(plainText, TestContext.Current.CancellationToken)).Should().BeNull();

        using var empty = new MemoryStream([]);
        (await detector.DetectAsync(empty, TestContext.Current.CancellationToken)).Should().BeNull();
        detector.Detect([], 0).Should().BeNull();
    }

    [Fact]
    public async Task IdentifiesValidOfficeOpenXmlDocxPackage()
    {
        var docx = CreateZip(
            ("[Content_Types].xml",
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml" />
                </Types>
                """),
            ("word/document.xml",
                "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" />"));

        var detector = new FileSignaturesUploadMimeDetector();
        using var source = new MemoryStream(docx);

        var detected = await detector.DetectAsync(source, TestContext.Current.CancellationToken);

        detected.Should().Be("application/vnd.openxmlformats-officedocument.wordprocessingml.document");
        source.Position.Should().Be(0);
    }

    [Fact]
    public async Task IdentifiesLargeValidDocxEvenWhenFileExceedsInspectionByteBudget()
    {
        var largeDocx = CreateZip(
            CompressionLevel.NoCompression,
            ("[Content_Types].xml",
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml" />
                </Types>
                """),
            ("word/document.xml", "<w:document />"),
            ("word/media/padding.bin", new string('A', 200_000)));

        largeDocx.Length.Should().BeGreaterThan(200_000);
        var detector = new FileSignaturesUploadMimeDetector(new() { InspectionBytes = 32 * 1024 });
        using var source = new MemoryStream(largeDocx);

        var detected = await detector.DetectAsync(source, TestContext.Current.CancellationToken);

        detected.Should().Be("application/vnd.openxmlformats-officedocument.wordprocessingml.document");
        source.Position.Should().Be(0);
    }

    [Fact]
    public async Task BlocksHostileOrOversizedOfficeOpenXmlManifestsAndFallsBackSafely()
    {
        var dtdDocx = CreateZip(
            ("[CONTENT_TYPES].XML",
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE Types [<!ENTITY lol "lol">]>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml" />
                </Types>
                """),
            ("word/document.xml", "<w:document />"));

        var oversizedManifest =
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
            + new string(' ', 8192)
            + "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\" /></Types>";
        var oversizedDocx = CreateZip(
            ("[Content_Types].xml", oversizedManifest),
            ("word/document.xml", "<w:document />"));

        var detector = new FileSignaturesUploadMimeDetector(new() { MaxOfficeOpenXmlManifestBytes = 1024 });

        using var dtdStream = new MemoryStream(dtdDocx);
        (await detector.DetectAsync(dtdStream, TestContext.Current.CancellationToken)).Should().Be("application/zip");

        using var oversizedStream = new MemoryStream(oversizedDocx);
        (await detector.DetectAsync(oversizedStream, TestContext.Current.CancellationToken)).Should()
            .Be("application/zip");

        var wordOnlyDetector = new FileSignaturesUploadMimeDetector(
            new()
            {
                Formats = [new Word()],
                MaxOfficeOpenXmlManifestBytes = 1024,
            });
        using var dtdWordOnly = new MemoryStream(dtdDocx);
        (await wordOnlyDetector.DetectAsync(dtdWordOnly, TestContext.Current.CancellationToken)).Should().BeNull();
    }

    [Fact]
    public void RejectsInvalidDetectBufferArguments()
    {
        var detector = new FileSignaturesUploadMimeDetector();

        Action nullBuffer = () => detector.Detect(null!, 0);
        nullBuffer.Should().ThrowExactly<ArgumentNullException>().WithParameterName("buffer");

        Action negativeCount = () => detector.Detect([1, 2], -1);
        negativeCount.Should().ThrowExactly<ArgumentOutOfRangeException>().WithParameterName("count");

        Action countTooLarge = () => detector.Detect([1, 2], 3);
        countTooLarge.Should().ThrowExactly<ArgumentOutOfRangeException>().WithParameterName("count");
    }

    [Fact]
    public async Task HandlesTruncatedCompoundFileBinaryFailClosedWithoutThrowing()
    {
        byte[] truncatedCfb = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x00, 0x01, 0x02];
        var detector = new FileSignaturesUploadMimeDetector();
        using var source = new MemoryStream(truncatedCfb);

        var detected = await detector.DetectAsync(source, TestContext.Current.CancellationToken);

        detected.Should().BeNull();
        source.Position.Should().Be(0);
    }

    [Fact]
    public async Task SupportsCustomFormatsAndFormatSubsetting()
    {
        var detector = new FileSignaturesUploadMimeDetector(
            new()
            {
                Formats = [new Pdf(), new CustomMagicFormat()],
            });

        using var custom = new MemoryStream("ACME1234payload"u8.ToArray());
        (await detector.DetectAsync(custom, TestContext.Current.CancellationToken)).Should().Be("application/x-acme");

        using var png = new MemoryStream(ValidPng);
        (await detector.DetectAsync(png, TestContext.Current.CancellationToken)).Should().BeNull();

        using var customForResult = new MemoryStream("ACME1234payload"u8.ToArray());
        var result = await detector.DetectResultAsync(
            customForResult,
            "widget.acme",
            TestContext.Current.CancellationToken);
        result.MimeType.Should().Be("application/x-acme");
        result.Extension.Should().Be(".acme");
        result.ExtensionMatchesMimeType.Should().BeTrue();

        var mismatch = detector.DetectResult("ACME1234payload"u8.ToArray(), 15, "widget.pdf");
        mismatch.MimeType.Should().Be("application/x-acme");
        mismatch.Extension.Should().Be(".acme");
        mismatch.ExtensionMatchesMimeType.Should().BeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4 * 1024 * 1024 + 1)]
    public void RejectsInspectionLimitsOutsideTheSupportedRange(int inspectionBytes)
    {
        Action create = () => _ = new FileSignaturesUploadMimeDetector(new() { InspectionBytes = inspectionBytes });
        create.Should().ThrowExactly<ArgumentOutOfRangeException>().WithParameterName("options.InspectionBytes");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1024 * 1024 + 1)]
    public void RejectsManifestLimitsOutsideTheSupportedRange(int manifestBytes)
    {
        Action create = () =>
            _ = new FileSignaturesUploadMimeDetector(new() { MaxOfficeOpenXmlManifestBytes = manifestBytes });
        create.Should().ThrowExactly<ArgumentOutOfRangeException>()
            .WithParameterName("options.MaxOfficeOpenXmlManifestBytes");
    }

    [Fact]
    public void RejectsEmptyOrNullContainingFormatCollections()
    {
        Action empty = () => _ = new FileSignaturesUploadMimeDetector(new() { Formats = [] });
        empty.Should().ThrowExactly<ArgumentException>().WithParameterName("options");

        Action withNull = () => _ = new FileSignaturesUploadMimeDetector(new() { Formats = [null!] });
        withNull.Should().ThrowExactly<ArgumentException>().WithParameterName("options");
    }

    [Fact]
    public async Task UseFileSignaturesMimeDetectorWiresDetectorIntoResolvedPipeline()
    {
        var stagingRoot = Path.Combine(Path.GetTempPath(), $"filetransfer-fsig-{Guid.NewGuid():N}");
        try
        {
            var services = new ServiceCollection();
            services.AddFileTransfer(ft => ft.AddPipeline(
                "docs",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = stagingRoot })
                    .AllowMimeTypes("application/pdf")
                    .UseFileSignaturesMimeDetector(
                        new FileSignaturesUploadMimeDetectorOptions { InspectionBytes = 4096 })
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

            result.Files.Should().ContainSingle().Which.File.MimeType.Should().Be("application/pdf");

            Func<Task> spoofed = () => pipeline.RunAsync(
                async (
                    workspace,
                    token) =>
                {
                    var (_, output) = workspace.CreateFile(new IncomingUpload("file", "fake.pdf"));
                    await using (output)
                    {
                        await output.WriteAsync(ValidPng, token);
                    }

                    return [];
                },
                storage,
                new UploadLimits(),
                cancellationToken: TestContext.Current.CancellationToken);

            var rejection = await spoofed.Should().ThrowExactlyAsync<UploadRejectedException>();
            rejection.Which.Error.Should().Be(UploadError.MimeNotAllowed);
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
    public void RegistersKeyedDetectorAndSupportsOptionsFactory()
    {
        var factoryCalled = false;
        var services = new ServiceCollection();
        services.AddFileSignaturesUploadMimeDetector("direct", new() { InspectionBytes = 2048 });
        services.AddFileTransfer(ft => ft
            .AddPipeline(
                "factory",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.GetTempPath() })
                    .AllowMimeTypes("application/pdf")
                    .UseFileSignaturesMimeDetector(_ =>
                    {
                        factoryCalled = true;
                        return new FileSignaturesUploadMimeDetectorOptions { InspectionBytes = 2048 };
                    })
                    .UseScanner(_ => new StubScanner()))
            .AddPipeline(
                "null-factory",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.GetTempPath() })
                    .AllowMimeTypes("application/pdf")
                    .UseFileSignaturesMimeDetector(_ => null!)
                    .UseScanner(_ => new StubScanner())));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        provider.GetRequiredKeyedService<IUploadMimeDetector>("direct")
            .Should().BeOfType<FileSignaturesUploadMimeDetector>();
        provider.GetRequiredKeyedService<UploadPipeline>("factory").Should().NotBeNull();
        factoryCalled.Should().BeTrue();

        Action resolveNull = () => _ = provider.GetRequiredKeyedService<UploadPipeline>("null-factory");
        resolveNull.Should().ThrowExactly<InvalidOperationException>();
    }

    private static byte[] CreateZip(params (string Name, string Content)[] entries) =>
        CreateZip(CompressionLevel.Optimal, entries);

    private static byte[] CreateZip(
        CompressionLevel compressionLevel,
        params (string Name, string Content)[] entries)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name, compressionLevel);
                using var writer = new StreamWriter(
                    entry.Open(),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write(content);
            }
        }

        return memory.ToArray();
    }

    private sealed class CustomMagicFormat()
        : FileFormat("ACME1234"u8.ToArray(), "application/x-acme", "acme");

    private sealed class NonSeekableMemoryStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override long Seek(
            long offset,
            SeekOrigin loc) => throw new NotSupportedException();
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
