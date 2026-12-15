using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore.Test;

public sealed class AsyncUploadExecutorTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "ft-async-exec-unit-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ExecuteAsync_EmitsPendingScanAndUploadAcceptedBeforeDispatchAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var jobStore = new InMemoryUploadJobStore();
        var events = new RecordingEventPublisher();
        var progress = new RecordingProgressNotifier();
        var eventNotifier = new DefaultUploadJobEventNotifier(events);
        var dispatcher = new DelegateDispatcherSelector(async (
            job,
            token) =>
        {
            // Simulate a Mode 2A worker or Mode 2B broker completing immediately upon dispatch.
            var workerProgress = progress.ForUser(job.OwnerId, job.JobId);
            await workerProgress.ReportAsync(new UploadProgress(UploadStage.Scanning, 1), token);
            await eventNotifier.NotifyBestEffortAsync(job, UploadEventType.ScanCompleted, token);
            await workerProgress.ReportAsync(new UploadProgress(UploadStage.Promoting, 1), token);
            await workerProgress.ReportAsync(new UploadProgress(UploadStage.Completed), token);
            await eventNotifier.NotifyBestEffortAsync(job, UploadEventType.UploadPromoted, token);
        });

        using var provider = BuildServiceProvider();
        var executor = new DefaultAsyncUploadExecutor(
            provider.GetRequiredService<IUploadExecutionScopeFactory>(),
            jobStore,
            dispatcher,
            new TestCancellationRegistry(),
            new DefaultUploadJobRuntimeServices(eventNotifier: eventNotifier, progressNotifier: progress));

        var jobId = Guid.NewGuid();
        var httpContext = CreateHttpContext(provider, "alice", jobId);

        var result = await executor.ExecuteAsync(httpContext, CreateOptions(), ct);

        result.Should().BeAssignableTo<IStatusCodeHttpResult>();
        ((IStatusCodeHttpResult)result).StatusCode.Should().Be(StatusCodes.Status202Accepted);

        events.Events.Select(e => e.EventType).Should().Equal(
            UploadEventType.UploadAccepted,
            UploadEventType.ScanCompleted,
            UploadEventType.UploadPromoted);
        progress.Stages.ToArray().Should().ContainInOrder(
            UploadStage.Receiving,
            UploadStage.CheckingMime,
            UploadStage.Storing,
            UploadStage.PendingScan,
            UploadStage.Scanning,
            UploadStage.Promoting,
            UploadStage.Completed);
    }

    [Fact]
    public async Task ExecuteAsync_WhenNoDispatcherAvailable_Returns503WithoutStagingJobOrPublishingEventsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var jobStore = new InMemoryUploadJobStore();
        var events = new RecordingEventPublisher();
        var progress = new RecordingProgressNotifier();
        var selector = new DefaultUploadJobDispatcherSelector(
        [
            new ExternalAsyncScanDispatcherAdapter(externalDispatcher: null),
        ]);

        using var provider = BuildServiceProvider();
        var executor = new DefaultAsyncUploadExecutor(
            provider.GetRequiredService<IUploadExecutionScopeFactory>(),
            jobStore,
            selector,
            new TestCancellationRegistry(),
            new DefaultUploadJobRuntimeServices(
                eventNotifier: new DefaultUploadJobEventNotifier(events),
                progressNotifier: progress));

        var jobId = Guid.NewGuid();
        var httpContext = CreateHttpContext(provider, "alice", jobId);
        var options = CreateOptions();
        options.Mode = UploadJobMode.CloudAsync;

        var result = await executor.ExecuteAsync(httpContext, options, ct);

        result.Should().BeAssignableTo<IStatusCodeHttpResult>();
        ((IStatusCodeHttpResult)result).StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        (await jobStore.GetAsync(jobId, ct)).Should().BeNull();
        Directory.Exists(Path.Combine(_root, "quarantine")).Should().BeFalse();
        events.Events.Should().BeEmpty();
        progress.Stages.Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_WhenDispatchThrowsBusy_RollsBackJobQuarantineAndEmitsFailureAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var jobStore = new InMemoryUploadJobStore();
        var events = new RecordingEventPublisher();
        var progress = new RecordingProgressNotifier();
        var dispatcher = new DelegateDispatcherSelector((
            _,
            _) => throw new UploadRejectedException(UploadError.Busy, "Queue is full."));

        using var provider = BuildServiceProvider();
        var executor = new DefaultAsyncUploadExecutor(
            provider.GetRequiredService<IUploadExecutionScopeFactory>(),
            jobStore,
            dispatcher,
            new TestCancellationRegistry(),
            new DefaultUploadJobRuntimeServices(
                eventNotifier: new DefaultUploadJobEventNotifier(events),
                progressNotifier: progress));

        var jobId = Guid.NewGuid();
        var httpContext = CreateHttpContext(provider, "alice", jobId);

        var result = await executor.ExecuteAsync(httpContext, CreateOptions(), ct);

        result.Should().BeAssignableTo<IStatusCodeHttpResult>();
        ((IStatusCodeHttpResult)result).StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        (await jobStore.GetAsync(jobId, ct)).Should().BeNull();
        Directory.EnumerateFiles(Path.Combine(_root, "quarantine")).Should().BeEmpty();

        var recordedEvents = events.Events.ToArray();
        recordedEvents.Select(e => e.EventType).Should().Equal(
            UploadEventType.UploadAccepted,
            UploadEventType.UploadFailed);
        recordedEvents[1].ErrorCode.Should().Be(nameof(UploadError.Busy));
        progress.Stages.ToArray().Should().ContainInOrder(
            UploadStage.PendingScan,
            UploadStage.Failed);
    }

    [Fact]
    public async Task ExecuteAsync_WhenRequestCanceledDuringDispatch_RollsBackJobAndEmitsCanceledAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var jobStore = new InMemoryUploadJobStore();
        var events = new RecordingEventPublisher();
        var progress = new RecordingProgressNotifier();
        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var dispatcher = new DelegateDispatcherSelector(async (
            _,
            token) =>
        {
            await requestCts.CancelAsync();
            token.ThrowIfCancellationRequested();
        });

        using var provider = BuildServiceProvider();
        var executor = new DefaultAsyncUploadExecutor(
            provider.GetRequiredService<IUploadExecutionScopeFactory>(),
            jobStore,
            dispatcher,
            new TestCancellationRegistry(),
            new DefaultUploadJobRuntimeServices(
                eventNotifier: new DefaultUploadJobEventNotifier(events),
                progressNotifier: progress));

        var jobId = Guid.NewGuid();
        var httpContext = CreateHttpContext(provider, "alice", jobId);

        var act = async () => await executor.ExecuteAsync(httpContext, CreateOptions(), requestCts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        (await jobStore.GetAsync(jobId, ct)).Should().BeNull();
        Directory.EnumerateFiles(Path.Combine(_root, "quarantine")).Should().BeEmpty();

        var recordedEvents = events.Events.ToArray();
        recordedEvents.Select(e => e.EventType).Should().Equal(
            UploadEventType.UploadAccepted,
            UploadEventType.UploadCanceled);
        recordedEvents[1].ErrorCode.Should().Be("Canceled");
        progress.Stages.ToArray().Should().ContainInOrder(
            UploadStage.PendingScan,
            UploadStage.Canceled);
    }

    [Fact]
    public async Task
        ProcessJobAsync_WhenJobAlreadyCanceledConcurrently_DoesNotEmitDuplicateOrConflictingTerminalEventAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var jobStore = new InMemoryUploadJobStore();
        var events = new RecordingEventPublisher();
        var progress = new RecordingProgressNotifier();
        var cancellationRegistry = new TestCancellationRegistry();
        var jobId = Guid.NewGuid();

        using var provider = BuildServiceProvider(
            scannerFactory: _ => new CancelingScanner(jobStore, jobId, cancellationRegistry));

        var quarantineDir = Path.Combine(_root, "quarantine");
        Directory.CreateDirectory(quarantineDir);
        var objectKey = Guid.NewGuid().ToString("N");
        var payload = Encoding.UTF8.GetBytes("concurrently canceled payload");
        await File.WriteAllBytesAsync(Path.Combine(quarantineDir, objectKey), payload, ct);

        var now = DateTimeOffset.UtcNow;
        var validated = new ValidatedUpload(
            objectKey,
            new IncomingUpload("files", "sample.txt"),
            "text/plain",
            payload.Length,
            ".txt",
            true,
            "sha256-dummy");
        await jobStore.CreateAsync(
            new UploadJob
            {
                JobId = jobId,
                OwnerId = "alice",
                Mode = UploadJobMode.DeferredWorker,
                Status = UploadJobStatus.PendingScan,
                PipelineName = "text",
                QuarantineTargetName = "quarantine",
                DestinationTargetName = "final",
                Files = [new UploadJobFile(validated, new StorageReceipt(objectKey))],
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                ExpiresAtUtc = now.AddHours(1),
            },
            ct);

        var processor = new DefaultUploadJobProcessor(
            provider.GetRequiredService<IUploadExecutionScopeFactory>(),
            jobStore,
            new DefaultUploadPromotionService(),
            cancellationRegistry,
            new DefaultUploadJobRuntimeServices(
                eventNotifier: new DefaultUploadJobEventNotifier(events),
                progressNotifier: progress));

        await processor.ProcessJobAsync(jobId, ct);

        (await jobStore.GetAsync(jobId, ct))!.Status.Should().Be(UploadJobStatus.Canceled);
        events.Events.Should().BeEmpty();
        progress.Stages.Should().NotContain(UploadStage.Canceled);
        progress.Stages.Should().NotContain(UploadStage.Completed);
    }

    [Fact]
    public void DefaultUploadJobDispatcherSelector_CanDispatchReflectsRegisteredDispatchers()
    {
        var selector = new DefaultUploadJobDispatcherSelector(
        [
            new ExternalAsyncScanDispatcherAdapter(externalDispatcher: null),
        ]);

        selector.CanDispatch(UploadJobMode.CloudAsync).Should().BeFalse();
        selector.CanDispatch(UploadJobMode.DeferredWorker).Should().BeFalse();
        selector.CanDispatch(UploadJobMode.DirectToCloud).Should().BeFalse();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static DefaultHttpContext CreateHttpContext(
        IServiceProvider serviceProvider,
        string userId,
        Guid jobId)
    {
        var context = new DefaultHttpContext
        {
            RequestServices = serviceProvider,
            User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, userId)],
                    "test")),
        };
        context.Request.Headers["X-Upload-Id"] = jobId.ToString("D");
        return context;
    }

    private static AsyncUploadEndpointOptions CreateOptions() => new()
    {
        SourceName = "stub",
        PipelineName = "text",
        QuarantineTargetName = "quarantine",
        DestinationTargetName = "final",
        AuthorizationPolicy = "upload",
    };

    private ServiceProvider BuildServiceProvider(
        Func<IServiceProvider, IUploadScanner>? scannerFactory = null)
    {
        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddAspNetCoreEndpoints()
            .AddStaging("shared", new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
            .AddSource<InMemoryUploadSource>("stub")
            .AddPipeline(
                "text",
                p => p
                    .UseStaging("shared")
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector(_ => new FixedMimeDetector("text/plain"))
                    .UseScanner(scannerFactory ?? (_ => new FixedVerdictScanner(ScanVerdict.Clean))))
            .AddDirectoryTarget("quarantine", Path.Combine(_root, "quarantine"))
            .AddDirectoryTarget("final", Path.Combine(_root, "final")));
        services.AddSingleton<IUploadExecutionScopeFactory, DefaultUploadExecutionScopeFactory>();
        return services.BuildServiceProvider(validateScopes: true);
    }

    private sealed class InMemoryUploadSource : IHttpUploadSource
    {
        private static readonly byte[] Payload = Encoding.UTF8.GetBytes("hello async upload\n");

        public UploadLimits DefaultLimits => UploadLimits.Buffered;

        public void ConfigureRequest(
            HttpContext context,
            UploadLimits effectiveLimits)
        {
        }

        public IUploadProgress CreateProgress(
            HttpContext context,
            IUploadProgress progress) => progress;

        public async Task<IReadOnlyList<UploadField>> ReceiveAsync(
            HttpContext context,
            UploadWorkspace workspace,
            IUploadProgress progress,
            CancellationToken cancellationToken)
        {
            var (_, output) = workspace.CreateFile(new IncomingUpload("files", "sample.txt"));
            await using (output)
            {
                await output.WriteAsync(Payload, cancellationToken);
            }

            return [];
        }
    }

    private sealed class FixedMimeDetector(string mimeType) : IUploadMimeDetector
    {
        public ValueTask<string?> DetectAsync(
            Stream source,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<string?>(mimeType);
    }

    private sealed class FixedVerdictScanner(ScanVerdict verdict) : IUploadScanner
    {
        public long MaximumFileBytes => 10L * 1024 * 1024;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(verdict);
    }

    private sealed class CancelingScanner(
        IUploadJobStore jobStore,
        Guid jobId,
        IUploadJobCancellationRegistry registry) : IUploadScanner
    {
        public long MaximumFileBytes => 10L * 1024 * 1024;

        public async Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken)
        {
            await jobStore.TryUpdateAsync(
                jobId,
                current => current with
                {
                    Status = UploadJobStatus.Canceled,
                    UpdatedAtUtc = DateTimeOffset.UtcNow,
                    ErrorCode = "Canceled",
                    ErrorMessage = "Canceled concurrently.",
                },
                CancellationToken.None);
            registry.TryCancel(jobId);
            cancellationToken.ThrowIfCancellationRequested();
            return ScanVerdict.Clean;
        }
    }

    private sealed class DelegateDispatcherSelector : IUploadJobDispatcherSelector
    {
        private readonly Func<UploadJob, CancellationToken, Task> _onDispatch;

        public DelegateDispatcherSelector(Func<UploadJob, CancellationToken, Task> onDispatch)
        {
            ArgumentNullException.ThrowIfNull(onDispatch);
            _onDispatch = onDispatch;
        }

        public Task DispatchAsync(
            UploadJob job,
            CancellationToken cancellationToken = default) =>
            _onDispatch(job, cancellationToken);
    }

    private sealed class TestCancellationRegistry : IUploadJobCancellationRegistry
    {
        private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _active = new();

        public CancellationTokenSource Register(
            Guid jobId,
            CancellationToken hostStoppingToken)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(hostStoppingToken);
            _active[jobId] = cts;
            return cts;
        }

        public void Unregister(
            Guid jobId,
            CancellationTokenSource cts) =>
            _active.TryRemove(new KeyValuePair<Guid, CancellationTokenSource>(jobId, cts));

        public bool TryCancel(Guid jobId)
        {
            if (_active.TryGetValue(jobId, out var cts))
            {
                cts.Cancel();
                return true;
            }

            return false;
        }
    }

    private sealed class RecordingEventPublisher : IUploadEventPublisher
    {
        public ConcurrentQueue<UploadDomainEvent> Events { get; } = new();

        public ValueTask PublishAsync(
            UploadDomainEvent domainEvent,
            CancellationToken cancellationToken = default)
        {
            Events.Enqueue(domainEvent);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingProgressNotifier : IUploadProgressNotifier
    {
        public ConcurrentQueue<UploadStage> Stages { get; } = new();

        public IUploadProgress ForUser(
            string userId,
            Guid operationId) => new Sink(Stages);

        private sealed class Sink(ConcurrentQueue<UploadStage> stages) : IUploadProgress
        {
            public ValueTask ReportAsync(
                UploadProgress progress,
                CancellationToken cancellationToken)
            {
                stages.Enqueue(progress.Stage);
                return ValueTask.CompletedTask;
            }
        }
    }
}
