using System.IO.Compression;
using System.Text;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes.Test;

public sealed class ManagedCodeMimeTypesUploadMimeDetectorTests
{
    private static readonly byte[] ValidPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [Fact]
    public async Task IdentifiesPdfAndPngFromNonZeroPositionAndRestoresPosition()
    {
        var content = "skip%PDF-1.7\nrest of the stream"u8.ToArray();
        using var source = new MemoryStream(content) { Position = 4 };
        var detector = new ManagedCodeMimeTypesUploadMimeDetector(new() { InspectionBytes = 64 });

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
        var detector = new ManagedCodeMimeTypesUploadMimeDetector();
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        using var pdfSeekable = new MemoryStream("%PDF-1.7\n"u8.ToArray());
        Func<Task> detectCanceled = () => detector.DetectAsync(pdfSeekable, canceled.Token).AsTask();
        await detectCanceled.Should().ThrowAsync<OperationCanceledException>();
        pdfSeekable.Position.Should().Be(0);

        using var nonSeekable = new NonSeekableMemoryStream(ValidPng);
        (await detector.DetectAsync(nonSeekable, TestContext.Current.CancellationToken)).Should().Be("image/png");

        using var unknownBinary = new MemoryStream([0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08]);
        (await detector.DetectAsync(unknownBinary, TestContext.Current.CancellationToken)).Should().BeNull();

        using var empty = new MemoryStream([]);
        (await detector.DetectAsync(empty, TestContext.Current.CancellationToken)).Should().BeNull();
        detector.Detect([], 0).Should().BeNull();
    }

    [Fact]
    public async Task IdentifiesValidOfficeOpenXmlDocxPackageIncludingLargeFiles()
    {
        var docx = CreateZip(
            CompressionLevel.NoCompression,
            ("[Content_Types].xml",
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml" />
                </Types>
                """),
            ("_rels/.rels",
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml" />
                </Relationships>
                """),
            ("word/document.xml",
                "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" />"),
            ("word/media/padding.bin", new string('A', 200_000)));

        docx.Length.Should().BeGreaterThan(200_000);
        var detector = new ManagedCodeMimeTypesUploadMimeDetector(new() { InspectionBytes = 32 * 1024 });
        using var source = new MemoryStream(docx);

        var detected = await detector.DetectAsync(source, TestContext.Current.CancellationToken);

        detected.Should().Be("application/vnd.openxmlformats-officedocument.wordprocessingml.document");
        source.Position.Should().Be(0);
    }

    [Fact]
    public async Task HandlesHostileOfficeOpenXmlAndTruncatedCompoundFileSafely()
    {
        var dtdDocx = CreateZip(
            CompressionLevel.Optimal,
            ("[Content_Types].xml",
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE Types [<!ENTITY lol "lol">]>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml" />
                </Types>
                """),
            ("_rels/.rels",
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml" />
                </Relationships>
                """),
            ("word/document.xml", "<w:document />"));

        var detector = new ManagedCodeMimeTypesUploadMimeDetector();

        using var dtdStream = new MemoryStream(dtdDocx);
        var dtdResult = await detector.DetectAsync(dtdStream, TestContext.Current.CancellationToken);
        dtdResult.Should().Be("application/zip");
        dtdStream.Position.Should().Be(0);

        byte[] truncatedCfb = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x00, 0x01, 0x02];
        using var cfbStream = new MemoryStream(truncatedCfb);
        var cfbResult = await detector.DetectAsync(cfbStream, TestContext.Current.CancellationToken);
        cfbResult.Should().Be("application/vnd.ms-office");
        cfbStream.Position.Should().Be(0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4 * 1024 * 1024 + 1)]
    public void RejectsInspectionLimitsOutsideTheSupportedRange(int inspectionBytes)
    {
        Action create = () =>
            _ = new ManagedCodeMimeTypesUploadMimeDetector(new() { InspectionBytes = inspectionBytes });
        create.Should().ThrowExactly<ArgumentOutOfRangeException>().WithParameterName("options.InspectionBytes");
    }

    [Fact]
    public void RejectsInvalidDetectBufferArguments()
    {
        var detector = new ManagedCodeMimeTypesUploadMimeDetector();

        Action nullBuffer = () => detector.Detect(null!, 0);
        nullBuffer.Should().ThrowExactly<ArgumentNullException>().WithParameterName("buffer");

        Action negativeCount = () => detector.Detect([1, 2], -1);
        negativeCount.Should().ThrowExactly<ArgumentOutOfRangeException>().WithParameterName("count");

        Action countTooLarge = () => detector.Detect([1, 2], 3);
        countTooLarge.Should().ThrowExactly<ArgumentOutOfRangeException>().WithParameterName("count");
    }

    [Fact]
    public async Task UseManagedCodeMimeTypesMimeDetectorWiresDetectorIntoResolvedPipeline()
    {
        var stagingRoot = Path.Combine(Path.GetTempPath(), $"filetransfer-mcmt-{Guid.NewGuid():N}");
        try
        {
            var services = new ServiceCollection();
            services.AddFileTransfer(ft => ft.AddPipeline(
                "docs",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = stagingRoot })
                    .AllowMimeTypes("application/pdf")
                    .UseManagedCodeMimeTypesMimeDetector(
                        new ManagedCodeMimeTypesUploadMimeDetectorOptions { InspectionBytes = 4096 })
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
                new ManagedCodeMimeTypesUploadMimeDetector().DetectResult(ValidPng, ValidPng.Length, "pic.png");
            directMatch.MimeType.Should().Be("image/png");
            directMatch.Extension.Should().Be(".png");
            directMatch.ExtensionMatchesMimeType.Should().BeTrue();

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
        services.AddManagedCodeMimeTypesUploadMimeDetector("direct", new() { InspectionBytes = 2048 });
        services.AddFileTransfer(ft => ft
            .AddPipeline(
                "factory",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.GetTempPath() })
                    .AllowMimeTypes("application/pdf")
                    .UseManagedCodeMimeTypesMimeDetector(_ =>
                    {
                        factoryCalled = true;
                        return new ManagedCodeMimeTypesUploadMimeDetectorOptions { InspectionBytes = 2048 };
                    })
                    .UseScanner(_ => new StubScanner()))
            .AddPipeline(
                "null-factory",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.GetTempPath() })
                    .AllowMimeTypes("application/pdf")
                    .UseManagedCodeMimeTypesMimeDetector(_ => null!)
                    .UseScanner(_ => new StubScanner())));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        provider.GetRequiredKeyedService<IUploadMimeDetector>("direct")
            .Should().BeOfType<ManagedCodeMimeTypesUploadMimeDetector>();
        provider.GetRequiredKeyedService<UploadPipeline>("factory").Should().NotBeNull();
        factoryCalled.Should().BeTrue();

        Action resolveNull = () => _ = provider.GetRequiredKeyedService<UploadPipeline>("null-factory");
        resolveNull.Should().ThrowExactly<InvalidOperationException>();
    }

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
