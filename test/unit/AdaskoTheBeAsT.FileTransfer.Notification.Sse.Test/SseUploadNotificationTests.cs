using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Notification.Sse.Test;

public sealed class SseUploadNotificationTests
{
    [Fact]
    public async Task BrokerIsolatesUsersAndFiltersOptionalOperationId()
    {
        var broker = new InMemoryUploadProgressStreamBroker();
        var opA = Guid.NewGuid();
        var opB = Guid.NewGuid();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var aliceAll = broker.SubscribeAsync("alice", operationId: null, cts.Token);
        var aliceOpA = broker.SubscribeAsync("alice", opA, cts.Token);
        var bobAll = broker.SubscribeAsync("bob", operationId: null, cts.Token);

        broker.ActiveConnectionCount.Should().Be(3);
        broker.GetUserConnectionCount("alice").Should().Be(2);
        broker.GetUserConnectionCount("bob").Should().Be(1);

        var msgOpA = new UploadProgressStreamMessage(
            UploadNotificationEventNames.UploadProgress,
            opA,
            new UploadProgressEvent(opA, "Storing", 1, 50, 100, 50));
        var msgOpB = new UploadProgressStreamMessage(
            UploadNotificationEventNames.UploadProgress,
            opB,
            new UploadProgressEvent(opB, "Completed", null, null, null, null));

        await broker.PublishAsync("alice", msgOpA, TestContext.Current.CancellationToken);
        await broker.PublishAsync("alice", msgOpB, TestContext.Current.CancellationToken);

        await using var aliceAllEnum = aliceAll.GetAsyncEnumerator(cts.Token);
        (await aliceAllEnum.MoveNextAsync()).Should().BeTrue();
        aliceAllEnum.Current.Should().Be(msgOpA);
        (await aliceAllEnum.MoveNextAsync()).Should().BeTrue();
        aliceAllEnum.Current.Should().Be(msgOpB);

        await using var aliceOpAEnum = aliceOpA.GetAsyncEnumerator(cts.Token);
        (await aliceOpAEnum.MoveNextAsync()).Should().BeTrue();
        aliceOpAEnum.Current.Should().Be(msgOpA);

        var bobMsg = new UploadProgressStreamMessage(
            UploadNotificationEventNames.UploadProgress,
            opA,
            new UploadProgressEvent(opA, "Receiving", null, 0, 10, 0));
        await broker.PublishAsync("bob", bobMsg, TestContext.Current.CancellationToken);

        await using var bobEnum = bobAll.GetAsyncEnumerator(cts.Token);
        (await bobEnum.MoveNextAsync()).Should().BeTrue();
        bobEnum.Current.Should().Be(bobMsg);

        await cts.CancelAsync();
        broker.ActiveConnectionCount.Should().Be(0);
        broker.GetUserConnectionCount("alice").Should().Be(0);
        broker.GetUserConnectionCount("bob").Should().Be(0);
    }

    [Fact]
    public async Task BrokerDropsOldestMessagesWhenChannelCapacityIsExceeded()
    {
        var broker = new InMemoryUploadProgressStreamBroker(
            new SseUploadNotificationOptions
            {
                ChannelCapacity = 2,
            });
        var opId = Guid.NewGuid();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var stream = broker.SubscribeAsync("alice", opId, cts.Token);

        for (var i = 1; i <= 4; i++)
        {
            await broker.PublishAsync(
                "alice",
                new UploadProgressStreamMessage(
                    UploadNotificationEventNames.UploadProgress,
                    opId,
                    new UploadProgressEvent(opId, "Storing", 1, i * 25, 100, i * 25)),
                TestContext.Current.CancellationToken);
        }

        var received = new List<UploadProgressEvent>();
        await using var enumerator = stream.GetAsyncEnumerator(cts.Token);
        (await enumerator.MoveNextAsync()).Should().BeTrue();
        received.Add((UploadProgressEvent)enumerator.Current.Payload);
        (await enumerator.MoveNextAsync()).Should().BeTrue();
        received.Add((UploadProgressEvent)enumerator.Current.Payload);

        received.Select(e => e.Percentage).Should().Equal(75, 100);
    }

    [Fact]
    public async Task BrokerEnforcesPerUserAndGlobalConnectionLimitsAndReleasesOnCancel()
    {
        var broker = new InMemoryUploadProgressStreamBroker(
            new SseUploadNotificationOptions
            {
                MaxConnectionsPerUser = 2,
                MaxTotalConnections = 3,
            });

        using var cts1 = new CancellationTokenSource();
        using var cts2 = new CancellationTokenSource();
        using var cts3 = new CancellationTokenSource();

        _ = broker.SubscribeAsync("alice", null, cts1.Token);
        _ = broker.SubscribeAsync("alice", null, cts2.Token);

        Action userLimit = () => _ = broker.SubscribeAsync("alice", null, TestContext.Current.CancellationToken);
        userLimit.Should()
            .ThrowExactly<SseConnectionLimitExceededException>()
            .Which.IsGlobalLimit.Should()
            .BeFalse();

        _ = broker.SubscribeAsync("bob", null, cts3.Token);

        Action globalLimit = () => _ = broker.SubscribeAsync("carol", null, TestContext.Current.CancellationToken);
        globalLimit.Should()
            .ThrowExactly<SseConnectionLimitExceededException>()
            .Which.IsGlobalLimit.Should()
            .BeTrue();

        await cts1.CancelAsync();
        broker.ActiveConnectionCount.Should().Be(2);
        broker.GetUserConnectionCount("alice").Should().Be(1);

        using var cts4 = new CancellationTokenSource();
        _ = broker.SubscribeAsync("carol", null, cts4.Token);
        broker.ActiveConnectionCount.Should().Be(3);

        await cts2.CancelAsync();
        await cts3.CancelAsync();
        await cts4.CancelAsync();
        broker.ActiveConnectionCount.Should().Be(0);
    }

    [Fact]
    public async Task SseTransportPublishesBatchFileAndStorageTargetEventsThroughUploadRequestProgress()
    {
        var broker = new InMemoryUploadProgressStreamBroker();
        var transport = new SseUploadProgressTransport(broker);
        var opId = Guid.NewGuid();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var stream = broker.SubscribeAsync("upload-owner", opId, cts.Token);

        var sink = transport.ForUser("upload-owner", opId);
        var wrapped = new UploadRequestProgress(sink, contentLength: 1000);

        await wrapped.ReportAsync(new UploadProgress(UploadStage.Receiving), TestContext.Current.CancellationToken);
        await wrapped.ReportFileAsync(
            new UploadFileProgress(1, UploadStage.Scanning, UploadFileStageStatus.Completed, 1000, 1000),
            TestContext.Current.CancellationToken);
        await wrapped.ReportMimeDetectorAsync(
            new UploadMimeDetectorProgress(1, "libmagic", UploadMimeDetectorStatus.Completed, "text/plain", ".txt", true),
            TestContext.Current.CancellationToken);
        await wrapped.ReportScannerAsync(
            new UploadScannerProgress(
                1,
                "ClamAV",
                UploadScannerStatus.Completed,
                ScanVerdict.Clean,
                DurationMilliseconds: 11,
                RulesOrDatabaseVersion: "db-27500"),
            TestContext.Current.CancellationToken);
        await wrapped.ReportStorageTargetAsync(
            new UploadStorageTargetProgress(1, "s3", UploadStorageTargetStatus.InProgress, 600, 1000, 300),
            TestContext.Current.CancellationToken);

        await using var enumerator = stream.GetAsyncEnumerator(cts.Token);
        (await enumerator.MoveNextAsync()).Should().BeTrue();
        enumerator.Current.EventType.Should().Be(UploadNotificationEventNames.UploadProgress);
        enumerator.Current.Payload.Should().Be(new UploadProgressEvent(opId, "Receiving", null, 0L, 1000L, 0));

        (await enumerator.MoveNextAsync()).Should().BeTrue();
        enumerator.Current.EventType.Should().Be(UploadNotificationEventNames.UploadFileProgress);
        enumerator.Current.Payload.Should().Be(
            new UploadFileProgressEvent(opId, 1, "Scanning", "Completed", 1000L, 1000L, 100));

        (await enumerator.MoveNextAsync()).Should().BeTrue();
        enumerator.Current.EventType.Should().Be(UploadNotificationEventNames.UploadMimeDetectorProgress);
        enumerator.Current.Payload.Should().Be(
            new UploadMimeDetectorProgressEvent(opId, 1, "libmagic", "Completed", "text/plain", ".txt", true, null));

        (await enumerator.MoveNextAsync()).Should().BeTrue();
        enumerator.Current.EventType.Should().Be(UploadNotificationEventNames.UploadScannerProgress);
        enumerator.Current.Payload.Should().Be(
            new UploadScannerProgressEvent(opId, 1, "ClamAV", "Completed", "Clean", null, null, 11, "db-27500"));

        (await enumerator.MoveNextAsync()).Should().BeTrue();
        enumerator.Current.EventType.Should().Be(UploadNotificationEventNames.UploadStorageTargetProgress);
        enumerator.Current.Payload.Should().Be(
            new UploadStorageTargetProgressEvent(opId, 1, "s3", "InProgress", 600L, 1000L, 60, 300L, 30, null));
    }

    [Fact]
    public void AddSseUploadNotificationsRegistersBrokerSlicesTransportAndRespectsCustomBackplane()
    {
        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddSseUploadNotifications(o => o.ChannelCapacity = 64)
            .AddSseUploadNotifications(o => o.ChannelCapacity = 256));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        provider.GetServices<IUploadProgressTransport>()
            .Should()
            .ContainSingle()
            .Which.Should()
            .BeOfType<SseUploadProgressTransport>();
        var pub = provider.GetRequiredService<IUploadProgressStreamPublisher>();
        var sub = provider.GetRequiredService<IUploadProgressStreamSubscriber>();
        pub.Should().BeSameAs(sub);
        provider.GetRequiredService<SseUploadNotificationOptions>().ChannelCapacity.Should().Be(256);

        // Verify custom distributed backplane registered beforehand is preserved (TryAddSingleton).
        var customServices = new ServiceCollection();
        var customBackplane = new CustomStreamBackplane();
        customServices.AddSingleton<IUploadProgressStreamPublisher>(customBackplane);
        customServices.AddSingleton<IUploadProgressStreamSubscriber>(customBackplane);
        customServices.AddFileTransfer(ft => ft.AddSseUploadNotifications());

        using var customProvider = customServices.BuildServiceProvider(validateScopes: true);
        customProvider.GetRequiredService<IUploadProgressStreamPublisher>().Should().BeSameAs(customBackplane);
        customProvider.GetRequiredService<IUploadProgressStreamSubscriber>().Should().BeSameAs(customBackplane);
    }

    [Fact]
    public void OptionsValidateRejectsInvalidBounds()
    {
        Action badCapacity = () => new SseUploadNotificationOptions { ChannelCapacity = 0 }.Validate();
        badCapacity.Should().ThrowExactly<ArgumentOutOfRangeException>();

        Action badUserCap = () => new SseUploadNotificationOptions
        {
            MaxConnectionsPerUser = 10,
            MaxTotalConnections = 5,
        }.Validate();
        badUserCap.Should().ThrowExactly<ArgumentOutOfRangeException>();

        Action badHeartbeat = () => new SseUploadNotificationOptions
        {
            HeartbeatInterval = TimeSpan.Zero,
        }.Validate();
        badHeartbeat.Should().ThrowExactly<ArgumentOutOfRangeException>();

        Action badDuration = () => new SseUploadNotificationOptions
        {
            MaxConnectionDuration = TimeSpan.Zero,
        }.Validate();
        badDuration.Should().ThrowExactly<ArgumentOutOfRangeException>();

        Action nullPublisher = () => _ = new SseUploadProgressTransport(null!);
        nullPublisher.Should().ThrowExactly<ArgumentNullException>();

        var broker = new InMemoryUploadProgressStreamBroker();
        Action emptyOpId = () => _ = broker.SubscribeAsync("alice", Guid.Empty, TestContext.Current.CancellationToken);
        emptyOpId.Should().ThrowExactly<ArgumentException>();
    }

    [Fact]
    public void MapUploadProgressStreamThrowsWhenSseServicesAreNotRegistered()
    {
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder();
        using var app = builder.Build();
        Action mapWithoutRegistration = () => app.MapSseUploadNotifications("/events/upload-progress", "UploadPolicy");
        mapWithoutRegistration.Should().ThrowExactly<InvalidOperationException>()
            .WithMessage("*AddSseUploadNotifications*");
    }

    private sealed class CustomStreamBackplane :
        IUploadProgressStreamPublisher,
        IUploadProgressStreamSubscriber
    {
        public ValueTask PublishAsync(
            string userId,
            UploadProgressStreamMessage message,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public async IAsyncEnumerable<UploadProgressStreamMessage> SubscribeAsync(
            string userId,
            Guid? operationId,
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
