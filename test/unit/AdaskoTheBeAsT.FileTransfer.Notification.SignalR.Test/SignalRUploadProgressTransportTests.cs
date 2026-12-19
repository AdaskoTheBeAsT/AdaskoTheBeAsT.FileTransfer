using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace AdaskoTheBeAsT.FileTransfer.Notification.SignalR.Test;

public sealed class SignalRUploadProgressTransportTests
{
    [Fact]
    public async Task SendsUnifiedBatchProgressEventToTheRequestedUser()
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

        var progress = new SignalRUploadProgressTransport(context.Object).ForUser("upload-owner", id);
        await progress.ReportAsync(
            new UploadProgress(UploadStage.Storing, 2, 3, 12),
            TestContext.Current.CancellationToken);

        messages.Keys.Should().ContainSingle().Which.Should().Be(UploadNotificationEventNames.UploadProgress);
        messages[UploadNotificationEventNames.UploadProgress]
            .Should()
            .ContainSingle()
            .Which.Should()
            .Be(new UploadProgressEvent(id, "Storing", 2, 3L, 12L, 25));
    }

    [Fact]
    public async Task SendsUnifiedFileProgressEventToTheRequestedUser()
    {
        var id = Guid.NewGuid();
        string? capturedMethod = null;
        object?[]? capturedArgs = null;
        var client = new Mock<IClientProxy>(MockBehavior.Strict);
        client.Setup(proxy => proxy.SendCoreAsync(
                UploadNotificationEventNames.UploadFileProgress,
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

        var progress = (IUploadFileProgress)new SignalRUploadProgressTransport(context.Object)
            .ForUser("upload-owner", id);
        await progress.ReportFileAsync(
            new UploadFileProgress(1, UploadStage.Scanning, UploadFileStageStatus.Completed, 50, 100),
            TestContext.Current.CancellationToken);

        capturedMethod.Should().Be(UploadNotificationEventNames.UploadFileProgress);
        capturedArgs.Should()
            .ContainSingle()
            .Which.Should()
            .Be(new UploadFileProgressEvent(id, 1, "Scanning", "Completed", 50L, 100L, 50));
    }

    [Fact]
    public async Task ForwardsPerStoreAndAggregatedAverageProgressThroughRequestProgressAndSignalR()
    {
        var id = Guid.NewGuid();
        string? capturedMethod = null;
        object?[]? capturedArgs = null;
        var client = new Mock<IClientProxy>(MockBehavior.Strict);
        client.Setup(proxy => proxy.SendCoreAsync(
                UploadNotificationEventNames.UploadStorageTargetProgress,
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

        var signalR = new SignalRUploadProgressTransport(context.Object).ForUser("upload-owner", id);
        var wrapped = new UploadRequestProgress(signalR, contentLength: 1000);

        await wrapped.ReportStorageTargetAsync(
            new UploadStorageTargetProgress(1, "artifactory", UploadStorageTargetStatus.InProgress, 600, 1000, 300),
            TestContext.Current.CancellationToken);

        capturedMethod.Should().Be(UploadNotificationEventNames.UploadStorageTargetProgress);
        capturedArgs.Should()
            .ContainSingle()
            .Which.Should()
            .Be(
                new UploadStorageTargetProgressEvent(
                    id,
                    1,
                    "artifactory",
                    "InProgress",
                    600L,
                    1000L,
                    60,
                    300L,
                    30,
                    null));
    }

    [Fact]
    public void AddSignalRUploadNotificationsRegistersTransportOnceAndComposesWithNotifier()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFileTransfer(ft => ft
            .AddSignalRUploadNotifications()
            .AddSignalRUploadNotifications(o => o.MaximumReceiveMessageSize = 64 * 1024));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var transports = provider.GetServices<IUploadProgressTransport>().ToList();
        transports.Should().ContainSingle().Which.Should().BeOfType<SignalRUploadProgressTransport>();
        provider.GetRequiredService<IUploadProgressNotifier>().Should().BeOfType<CompositeUploadProgressNotifier>();
    }

    [Fact]
    public async Task ForwardsPerMimeDetectorAndPerScannerProgressThroughRequestProgressAndSignalR()
    {
        var id = Guid.NewGuid();
        var messages = new List<(string Method, object? Payload)>();
        var client = new Mock<IClientProxy>(MockBehavior.Strict);
        client.Setup(proxy => proxy.SendCoreAsync(
                It.IsAny<string>(),
                It.IsAny<object?[]>(),
                It.IsAny<CancellationToken>()))
            .Callback((
                string method,
                object?[] args,
                CancellationToken _) => messages.Add((method, args.Single())))
            .Returns(Task.CompletedTask);
        var clients = new Mock<IHubClients>(MockBehavior.Strict);
        clients.Setup(hub => hub.User("upload-owner")).Returns(client.Object);
        var context = new Mock<IHubContext<UploadProgressHub>>(MockBehavior.Strict);
        context.SetupGet(hub => hub.Clients).Returns(clients.Object);

        var signalR = new SignalRUploadProgressTransport(context.Object).ForUser("upload-owner", id);
        var wrapped = new UploadRequestProgress(signalR, contentLength: 1000);

        await wrapped.ReportMimeDetectorAsync(
            new UploadMimeDetectorProgress(1, "file-signatures", UploadMimeDetectorStatus.Completed, "image/png", ".png", true),
            TestContext.Current.CancellationToken);
        await wrapped.ReportScannerAsync(
            new UploadScannerProgress(
                1,
                "YARA-X",
                UploadScannerStatus.Completed,
                ScanVerdict.Infected,
                Detail: "Rule_Suspicious",
                DurationMilliseconds: 7.5,
                RulesOrDatabaseVersion: "rules-v2"),
            TestContext.Current.CancellationToken);

        messages.Should().HaveCount(2);
        messages[0].Method.Should().Be(UploadNotificationEventNames.UploadMimeDetectorProgress);
        messages[0].Payload.Should().Be(
            new UploadMimeDetectorProgressEvent(id, 1, "file-signatures", "Completed", "image/png", ".png", true, null));
        messages[1].Method.Should().Be(UploadNotificationEventNames.UploadScannerProgress);
        messages[1].Payload.Should().Be(
            new UploadScannerProgressEvent(id, 1, "YARA-X", "Completed", "Infected", "Rule_Suspicious", null, 7.5, "rules-v2"));
    }

    [Fact]
    public void ConstructorRejectsNullHubContext()
    {
        Action act = () => _ = new SignalRUploadProgressTransport(null!);
        act.Should().ThrowExactly<ArgumentNullException>();
    }
}
