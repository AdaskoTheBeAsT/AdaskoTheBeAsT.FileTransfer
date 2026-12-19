using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection.Test;

public sealed class NotificationTransportRegistrationTests
{
    [Fact]
    public void AddFileTransferRegistersCompositeNotifierReturningNullProgressWhenNoTransportsAdded()
    {
        var services = new ServiceCollection();
        services.AddFileTransfer();

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var notifier = provider.GetRequiredService<IUploadProgressNotifier>();
        notifier.Should().BeOfType<CompositeUploadProgressNotifier>();
        notifier.ForUser("owner", Guid.NewGuid()).Should().BeSameAs(NullUploadProgress.Instance);
    }

    [Fact]
    public async Task AddUploadProgressTransportComposesMultipleDistinctTransportsAndDeduplicatesByType()
    {
        var recordedA = new List<UploadProgress>();
        var recordedB = new List<UploadProgress>();
        var services = new ServiceCollection();
        services.AddSingleton(recordedA);
        services.AddFileTransfer(ft => ft
            .AddUploadProgressTransport<TransportA>()
            .AddUploadProgressTransport<TransportA>()
            .AddUploadProgressTransport(_ => new TransportB(recordedB)));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        provider.GetServices<IUploadProgressTransport>().Should().HaveCount(2);

        var notifier = provider.GetRequiredService<IUploadProgressNotifier>();
        var progress = notifier.ForUser("owner", Guid.NewGuid());
        var update = new UploadProgress(UploadStage.Scanning, 1);
        await progress.ReportAsync(update, TestContext.Current.CancellationToken);

        recordedA.Should().ContainSingle().Which.Should().Be(update);
        recordedB.Should().ContainSingle().Which.Should().Be(update);
    }

    private sealed class TransportA(List<UploadProgress> log) : IUploadProgressTransport
    {
        public IUploadProgress ForUser(
            string userId,
            Guid operationId) => new ListSink(log);
    }

    private sealed class TransportB(List<UploadProgress> log) : IUploadProgressTransport
    {
        public IUploadProgress ForUser(
            string userId,
            Guid operationId) => new ListSink(log);
    }

    private sealed class ListSink(List<UploadProgress> log) : IUploadProgress
    {
        public ValueTask ReportAsync(
            UploadProgress progress,
            CancellationToken cancellationToken)
        {
            log.Add(progress);
            return ValueTask.CompletedTask;
        }
    }
}
