using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace AdaskoTheBeAsT.FileTransfer.Detector.Libmagic.Test;

public sealed class MimeServiceCollectionExtensionsTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "ft-lib-ext-" + Guid.NewGuid().ToString("N"));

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
        services.AddLibmagicUploadMimeDetector("keyed", new LibmagicUploadMimeDetectorOptions { InspectionBytes = 128 });
        services.AddFileTransfer(ft => ft
            .AddStaging("s", new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
            .AddPipeline(
                "p1",
                p => p
                    .UseStaging("s")
                    .AllowMimeTypes("application/pdf")
                    .UseLibmagicMimeDetector(_ => new LibmagicUploadMimeDetectorOptions { InspectionBytes = 128 })
                    .AddLibmagicMimeDetector(_ => new LibmagicUploadMimeDetectorOptions { InspectionBytes = 128 })
                    .UseScanner(_ => scanMock.Object))
            .AddPipeline(
                "p-null-use",
                p => p
                    .UseStaging("s")
                    .AllowMimeTypes("application/pdf")
                    .UseLibmagicMimeDetector(_ => null!)
                    .UseScanner(_ => scanMock.Object))
            .AddPipeline(
                "p-null-add",
                p => p
                    .UseStaging("s")
                    .AllowMimeTypes("application/pdf")
                    .AddLibmagicMimeDetector(_ => null!)
                    .UseScanner(_ => scanMock.Object)));

        using var sp = services.BuildServiceProvider(validateScopes: true);
        sp.GetRequiredKeyedService<IUploadMimeDetector>("keyed")
            .Should().BeOfType<LibmagicUploadMimeDetector>();
        sp.GetRequiredKeyedService<UploadPipeline>("p1").Should().NotBeNull();

        Action nullUse = () => sp.GetRequiredKeyedService<UploadPipeline>("p-null-use");
        nullUse.Should().ThrowExactly<InvalidOperationException>();
        Action nullAdd = () => sp.GetRequiredKeyedService<UploadPipeline>("p-null-add");
        nullAdd.Should().ThrowExactly<InvalidOperationException>();
    }
}
