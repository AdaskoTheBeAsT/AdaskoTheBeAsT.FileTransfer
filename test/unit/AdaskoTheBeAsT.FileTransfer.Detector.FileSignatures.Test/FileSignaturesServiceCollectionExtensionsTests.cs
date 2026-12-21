using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using FileSignatures.Formats;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace AdaskoTheBeAsT.FileTransfer.Detector.FileSignatures.Test;

public sealed class FileSignaturesServiceCollectionExtensionsTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "ft-fs-ext-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void AllUseAddAndKeyedOverloadsRegisterDetectorsAndRejectNullFactoryResults()
    {
        var scanMock = new Mock<IUploadScanner>(MockBehavior.Strict);
        scanMock.SetupGet(s => s.MaximumFileBytes).Returns(1024L * 1024L);

        var services = new ServiceCollection();
        services.AddFileSignaturesUploadMimeDetector(
            "keyed",
            new FileSignaturesUploadMimeDetectorOptions
            {
                InspectionBytes = 128,
                Formats = [new Pdf()],
            });
        services.AddFileTransfer(ft => ft
            .AddStaging("s", new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
            .AddPipeline(
                "p1",
                p => p
                    .UseStaging("s")
                    .AllowMimeTypes("application/pdf")
                    .UseFileSignaturesMimeDetector()
                    .AddFileSignaturesMimeDetector(_ => new FileSignaturesUploadMimeDetectorOptions { InspectionBytes = 128 })
                    .UseScanner(_ => scanMock.Object))
            .AddPipeline(
                "p-null-add",
                p => p
                    .UseStaging("s")
                    .AllowMimeTypes("application/pdf")
                    .AddFileSignaturesMimeDetector(_ => null!)
                    .UseScanner(_ => scanMock.Object)));

        using var sp = services.BuildServiceProvider(validateScopes: true);
        sp.GetRequiredKeyedService<IUploadMimeDetector>("keyed")
            .Should().BeOfType<FileSignaturesUploadMimeDetector>();
        sp.GetRequiredKeyedService<UploadPipeline>("p1").Should().NotBeNull();

        Action nullFactory = () => sp.GetRequiredKeyedService<UploadPipeline>("p-null-add");
        nullFactory.Should().ThrowExactly<InvalidOperationException>();
    }

    [Fact]
    public void DetectResultHandlesShortUnknownPayloadAndPlainZipWithoutContentTypesManifest()
    {
        var detector = new FileSignaturesUploadMimeDetector(new());

        var unknown = detector.DetectResult([0x01, 0x02, 0x03], 3, "unknown.bin");
        unknown.MimeType.Should().BeNull();
        unknown.Extension.Should().BeNull();
        unknown.ExtensionMatchesMimeType.Should().BeFalse();

        using var zipStream = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(zipStream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("notes.txt");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("plain zip entry");
        }

        var zipBytes = zipStream.ToArray();
        var zipResult = detector.DetectResult(zipBytes, zipBytes.Length, "archive.zip");
        zipResult.MimeType.Should().Be("application/zip");
        zipResult.Extension.Should().Be(".zip");
        zipResult.ExtensionMatchesMimeType.Should().BeTrue();
    }
}
