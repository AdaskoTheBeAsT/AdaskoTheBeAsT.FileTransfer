using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore.Test;

public sealed class SignalRUploadProgressTests
{
    [Fact]
    public async Task SendsBothProgressContractsToTheRequestedUser()
    {
        var id = Guid.NewGuid();
        var messages = new Dictionary<string, object?[]>();
        var client = new Mock<IClientProxy>(MockBehavior.Strict);
        client.Setup(proxy => proxy.SendCoreAsync(
                It.IsAny<string>(),
                It.IsAny<object?[]>(),
                It.IsAny<CancellationToken>()))
            .Callback((
                string method,
                object?[] args,
                CancellationToken _) => messages.Add(method, args))
            .Returns(Task.CompletedTask);
        var clients = new Mock<IHubClients>(MockBehavior.Strict);
        clients.Setup(hub => hub.User("upload-owner")).Returns(client.Object);
        var context = new Mock<IHubContext<UploadProgressHub>>(MockBehavior.Strict);
        context.SetupGet(hub => hub.Clients).Returns(clients.Object);

        var progress = new SignalRUploadProgress(context.Object).ForUser("upload-owner", id);
        await progress.ReportAsync(
            new UploadProgress(UploadStage.Storing, 2, 3, 12),
            TestContext.Current.CancellationToken);

        messages.Keys.Should().BeEquivalentTo("UploadProgressDetailed", "UploadProgress");
        messages["UploadProgressDetailed"].Should().Equal(id, "Storing", 2, 3L, 12L, 25);
        messages["UploadProgress"].Should().Equal(id, "Storing", 2, 3L, 12L);
    }

    [Fact]
    public async Task ForwardsPerStoreAndAggregatedAverageProgressThroughRequestProgressAndSignalR()
    {
        var id = Guid.NewGuid();
        string? capturedMethod = null;
        object?[]? capturedArgs = null;
        var client = new Mock<IClientProxy>(MockBehavior.Strict);
        client.Setup(proxy => proxy.SendCoreAsync(
                "UploadStorageTargetProgress",
                It.IsAny<object?[]>(),
                It.IsAny<CancellationToken>()))
            .Callback((
                string method,
                object?[] args,
                CancellationToken _) =>
            {
                capturedMethod = method;
                capturedArgs = args;
            })
            .Returns(Task.CompletedTask);
        var clients = new Mock<IHubClients>(MockBehavior.Strict);
        clients.Setup(hub => hub.User("upload-owner")).Returns(client.Object);
        var context = new Mock<IHubContext<UploadProgressHub>>(MockBehavior.Strict);
        context.SetupGet(hub => hub.Clients).Returns(clients.Object);

        var signalR = new SignalRUploadProgress(context.Object).ForUser("upload-owner", id);
        var wrapped = new UploadRequestProgress(signalR, contentLength: 1000);

        await wrapped.ReportStorageTargetAsync(
            new UploadStorageTargetProgress(1, "artifactory", UploadStorageTargetStatus.InProgress, 600, 1000, 300),
            TestContext.Current.CancellationToken);

        capturedMethod.Should().Be("UploadStorageTargetProgress");
        capturedArgs.Should().ContainSingle();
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
