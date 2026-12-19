using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore.Test;

public sealed class AspNetCoreBuilderTests
{
    [Fact]
    public void AddUploadEndpointsRegistersCompositeNotifierWithoutRequiringSignalR()
    {
        var services = new ServiceCollection();
        services.AddUploadEndpoints();

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var notifier = provider.GetRequiredService<IUploadProgressNotifier>();
        notifier.Should().BeOfType<CompositeUploadProgressNotifier>();
        notifier.ForUser("upload-owner", Guid.NewGuid()).Should().BeSameAs(NullUploadProgress.Instance);
    }

    [Fact]
    public void BuilderRegistersSourcesRejectsDuplicatesAndSupportsReplaceSource()
    {
        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddBufferedFormSource("buffered", o => o.DefaultLimits = new UploadLimits { MaxFileBytes = 1024 }));

        Action duplicate = () => services.AddFileTransfer(ft => ft.AddBufferedFormSource("buffered"));
        duplicate.Should().ThrowExactly<InvalidOperationException>().WithMessage("*source*'buffered'*");

        services.AddFileTransfer(ft => ft.ReplaceSource<StubSource>("buffered"));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        provider.GetRequiredService<IHttpUploadExecutor>().Should().NotBeNull();
        provider.GetRequiredKeyedService<IHttpUploadSource>("buffered").Should().BeOfType<StubSource>();
        provider.GetRequiredService<IFileTransferRegistry>().Sources.Should().Contain("buffered");
    }

    private sealed class StubSource : IHttpUploadSource
    {
        public UploadLimits DefaultLimits => new();

        public void ConfigureRequest(
            HttpContext context,
            UploadLimits effectiveLimits)
        {
        }

        public IUploadProgress CreateProgress(
            HttpContext context,
            IUploadProgress progress) => progress;

        public Task<IReadOnlyList<UploadField>> ReceiveAsync(
            HttpContext context,
            UploadWorkspace workspace,
            IUploadProgress progress,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
