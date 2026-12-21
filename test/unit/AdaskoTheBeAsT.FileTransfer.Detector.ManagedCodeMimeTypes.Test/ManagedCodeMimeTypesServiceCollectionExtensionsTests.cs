using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes.Test;

public sealed class ManagedCodeMimeTypesServiceCollectionExtensionsTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "ft-mc-ext-" + Guid.NewGuid().ToString("N"));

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
        services.AddManagedCodeMimeTypesUploadMimeDetector(
            "keyed",
            new ManagedCodeMimeTypesUploadMimeDetectorOptions { InspectionBytes = 128 });
        services.AddFileTransfer(ft => ft
            .AddStaging("s", new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
            .AddPipeline(
                "p1",
                p => p
                    .UseStaging("s")
                    .AllowMimeTypes("application/pdf")
                    .UseManagedCodeMimeTypesMimeDetector()
                    .AddManagedCodeMimeTypesMimeDetector(_ => new ManagedCodeMimeTypesUploadMimeDetectorOptions { InspectionBytes = 128 })
                    .UseScanner(_ => scanMock.Object))
            .AddPipeline(
                "p-null-add",
                p => p
                    .UseStaging("s")
                    .AllowMimeTypes("application/pdf")
                    .AddManagedCodeMimeTypesMimeDetector(_ => null!)
                    .UseScanner(_ => scanMock.Object)));

        using var sp = services.BuildServiceProvider(validateScopes: true);
        sp.GetRequiredKeyedService<IUploadMimeDetector>("keyed")
            .Should().BeOfType<ManagedCodeMimeTypesUploadMimeDetector>();
        sp.GetRequiredKeyedService<UploadPipeline>("p1").Should().NotBeNull();

        Action nullAdd = () => sp.GetRequiredKeyedService<UploadPipeline>("p-null-add");
        nullAdd.Should().ThrowExactly<InvalidOperationException>();
    }
}
