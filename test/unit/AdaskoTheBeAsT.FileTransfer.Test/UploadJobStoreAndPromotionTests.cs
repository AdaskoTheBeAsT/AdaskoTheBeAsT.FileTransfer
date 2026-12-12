using System.Text;
using AdaskoTheBeAsT.Storage.Abstractions;
using AwesomeAssertions;
using Moq;
using Xunit;

namespace AdaskoTheBeAsT.FileTransfer.Test;

public sealed class UploadJobStoreAndPromotionTests
{
    [Fact]
    public async Task InMemoryUploadJobStore_SupportsCreateCasTransitionUpdateListAndExpiryAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new InMemoryUploadJobStore();
        var t0 = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var job1 = CreateJob(Guid.NewGuid(), UploadJobStatus.PendingScan, t0, t0.AddMinutes(5));
        var job2 = CreateJob(Guid.NewGuid(), UploadJobStatus.Completed, t0, t0.AddMinutes(5));

        await store.CreateAsync(job1, ct);
        await store.CreateAsync(job2, ct);

        Func<Task> duplicate = async () => await store.CreateAsync(job1, ct);
        await duplicate.Should().ThrowAsync<InvalidOperationException>();

        (await store.GetAsync(job1.JobId, ct)).Should().Be(job1);

        var staleTransition = await store.TryTransitionAsync(
            job1.JobId,
            UploadJobStatus.Scanning,
            job1 with { Status = UploadJobStatus.Completed },
            ct);
        staleTransition.Should().BeFalse();

        var validTransition = await store.TryTransitionAsync(
            job1.JobId,
            UploadJobStatus.PendingScan,
            job1 with
            {
                Status = UploadJobStatus.Scanning,
                UpdatedAtUtc = t0.AddMinutes(1)
            },
            ct);
        validTransition.Should().BeTrue();

        var updated = await store.TryUpdateAsync(
            job1.JobId,
            current => current with { ErrorCode = "Note" },
            ct);
        updated.Should().NotBeNull();
        updated!.ErrorCode.Should().Be("Note");

        var scanning = await store.ListByStatusAsync(UploadJobStatus.Scanning, 10, ct);
        scanning.Should().ContainSingle().Which.JobId.Should().Be(job1.JobId);

        // At t0 + 10 min, job1 (non-terminal) is expired, while job2 (Completed) is excluded.
        var expired = await store.ListExpiredAsync(t0.AddMinutes(10), 10, ct);
        expired.Should().ContainSingle().Which.JobId.Should().Be(job1.JobId);

        await store.DeleteAsync(job1.JobId, ct);
        (await store.GetAsync(job1.JobId, ct)).Should().BeNull();
    }

    [Fact]
    public async Task DefaultUploadPromotionService_UsesZeroEgressServerSideCopyWhenStoreMatchesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var sharedStore = new Mock<IWriteStorage>(MockBehavior.Strict);
        var copyCapable = sharedStore.As<IServerSideCopyStorage>();

        copyCapable.Setup(s => s.CopyAsync(
                "quarantine/file-1",
                It.IsAny<string>(),
                false,
                "ver-1",
                ct))
            .ReturnsAsync(new StorageWriteReceipt("dest-key-1", Version: "ver-dest-1"));
        sharedStore.Setup(s => s.DeleteAsync(
                It.Is<StorageWriteReceipt>(r => r.Id == "quarantine/file-1" && r.Version == "ver-1"),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var quarantineAdapter = new StorageUploadAdapter(sharedStore.Object);
        var destinationAdapter = new StorageUploadAdapter(sharedStore.Object);
        var service = new DefaultUploadPromotionService();
        var job = CreateJob(Guid.NewGuid(), UploadJobStatus.Promoting, DateTimeOffset.UtcNow, null);

        var promoted = await service.PromoteBatchAsync(
            job,
            quarantineAdapter,
            quarantineDownloadStorage: null,
            destinationAdapter,
            cancellationToken: ct);

        promoted.Should().ContainSingle();
        promoted[0].DestinationReceipt.Should().Be(new StorageReceipt("dest-key-1", "ver-dest-1"));
        copyCapable.VerifyAll();
        sharedStore.VerifyAll();
    }

    [Fact]
    public async Task DefaultUploadPromotionService_TagInPlaceSetsVersionPinnedTagsWithoutDeletingQuarantineAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var tagStore = new Mock<IWriteStorage>(MockBehavior.Strict);
        var tagCapable = tagStore.As<IObjectTagStorage>();
        IReadOnlyDictionary<string, string>? capturedTags = null;

        tagCapable.Setup(s => s.SetTagsAsync(
                "quarantine/file-1",
                It.IsAny<IReadOnlyDictionary<string, string>>(),
                "ver-1",
                ct))
            .Callback<string, IReadOnlyDictionary<string, string>, string?, CancellationToken>((
                _,
                tags,
                _,
                _) => capturedTags = tags)
            .Returns(Task.CompletedTask);

        var adapter = new StorageUploadAdapter(tagStore.Object);
        var service = new DefaultUploadPromotionService();
        var job = CreateJob(Guid.NewGuid(), UploadJobStatus.Promoting, DateTimeOffset.UtcNow, null) with
        {
            PromotionMode = UploadPromotionMode.TagInPlace,
        };

        var promoted = await service.PromoteBatchAsync(
            job,
            adapter,
            quarantineDownloadStorage: null,
            adapter,
            cancellationToken: ct);

        promoted.Should().ContainSingle();
        promoted[0].DestinationReceipt.Should().Be(job.Files[0].QuarantineReceipt);
        capturedTags.Should().NotBeNull();
        capturedTags!["scan-verdict"].Should().Be("clean");
        capturedTags["sha256"].Should().Be("abc123");
        capturedTags["upload-job-id"].Should().Be(job.JobId.ToString("D"));
        tagCapable.VerifyAll();
        tagStore.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DefaultUploadPromotionService_StreamingFallback_ChecksLengthAndRollsBackOnFailureAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var quarantine = new InMemoryDualStorage();
        var destination = new FailingOnSecondStoreStorage();

        var payload1 = Encoding.UTF8.GetBytes("hello-one");
        var payload2 = Encoding.UTF8.GetBytes("hello-two-drift");
        quarantine.Seed("q-1", "v1", payload1);
        quarantine.Seed("q-2", "v2", payload2);

        var file1 = new UploadJobFile(
            new ValidatedUpload("k1", new IncomingUpload("files", "a.txt"), "text/plain", payload1.Length, ".txt"),
            new StorageReceipt("q-1", "v1"));
        var file2 = new UploadJobFile(
            new ValidatedUpload("k2", new IncomingUpload("files", "b.txt"), "text/plain", payload2.Length, ".txt"),
            new StorageReceipt("q-2", "v2"));

        var job = new UploadJob
        {
            JobId = Guid.NewGuid(),
            OwnerId = "alice",
            Mode = UploadJobMode.DeferredWorker,
            Status = UploadJobStatus.Promoting,
            PipelineName = "default",
            QuarantineTargetName = "quarantine",
            DestinationTargetName = "final",
            Files = [file1, file2],
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
        };

        var service = new DefaultUploadPromotionService();
        Func<Task> act = async () => await service.PromoteBatchAsync(
            job,
            quarantine,
            quarantine,
            destination,
            cancellationToken: ct);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Simulated destination failure*");

        // First written destination object must be rolled back, and quarantine objects must remain untouched.
        destination.DeletedReceipts.Should().ContainSingle();
        quarantine.DeletedReceipts.Should().BeEmpty();

        // Also test length-drift TOCTOU rejection.
        var driftedFile = new UploadJobFile(
            new ValidatedUpload("k1", new IncomingUpload("files", "a.txt"), "text/plain", payload1.Length + 5, ".txt"),
            new StorageReceipt("q-1", "v1"));
        var driftedJob = job with { Files = [driftedFile] };

        Func<Task> actDrift = async () => await service.PromoteBatchAsync(
            driftedJob,
            quarantine,
            quarantine,
            new InMemoryDualStorage(),
            cancellationToken: ct);

        var ex = await actDrift.Should().ThrowAsync<UploadRejectedException>();
        ex.Which.Error.Should().Be(UploadError.ScanIncomplete);
    }


    [Fact]
    public async Task DefaultUploadPromotionService_UsesCustomPluggableStrategyByPriorityAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var customStrategy = new Mock<IUploadPromotionStrategy>(MockBehavior.Strict);
        customStrategy.SetupGet(s => s.StrategyName).Returns("custom_zero_copy");
        customStrategy.SetupGet(s => s.Priority).Returns(500);
        customStrategy.SetupGet(s => s.DeletesQuarantineAfterCommit).Returns(false);
        customStrategy.Setup(s => s.CanPromote(It.IsAny<UploadPromotionContext>())).Returns(true);
        customStrategy.Setup(s => s.PromoteAsync(It.IsAny<UploadPromotionContext>(), ct))
            .ReturnsAsync(new PromotionResult(new StorageReceipt("custom/promoted-1", "v-custom"), "custom_zero_copy"));

        var quarantine = new InMemoryDualStorage();
        var destination = new InMemoryDualStorage();
        var job = CreateJob(Guid.NewGuid(), UploadJobStatus.Promoting, DateTimeOffset.UtcNow, null);

        var service = new DefaultUploadPromotionService(
            [.. DefaultUploadPromotionService.CreateDefaultStrategies(), customStrategy.Object]);
        var promoted = await service.PromoteBatchAsync(job, quarantine, quarantine, destination, null, ct);

        promoted.Should().ContainSingle();
        promoted[0].DestinationReceipt.Should().Be(new StorageReceipt("custom/promoted-1", "v-custom"));
        quarantine.DeletedReceipts.Should().BeEmpty();
        customStrategy.Verify(s => s.PromoteAsync(It.IsAny<UploadPromotionContext>(), ct), Times.Once);
    }

    [Fact]
    public async Task StorageCapabilityResolver_DiscoversCapabilitiesThroughDecoratorChainAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var layer0 = new Mock<IWriteStorage>(MockBehavior.Strict);
        var tagStorage = layer0.As<IObjectTagStorage>();
        IReadOnlyDictionary<string, string>? appliedTags = null;

        tagStorage.Setup(t => t.SetTagsAsync(
                "quarantine/file-1",
                It.IsAny<IReadOnlyDictionary<string, string>>(),
                "ver-1",
                ct))
            .Callback<string, IReadOnlyDictionary<string, string>, string?, CancellationToken>((
                _,
                tags,
                _,
                _) => appliedTags = tags)
            .Returns(Task.CompletedTask);

        // Wrap StorageUploadAdapter in a custom decorator that forwards IStorageCapabilityProvider.
        IUploadStorage decorated = new CapabilityForwardingUploadStorageDecorator(
            new StorageUploadAdapter(layer0.Object));

        StorageCapabilityResolver.TryResolve<IObjectTagStorage>(decorated).Should().NotBeNull();

        var job = CreateJob(Guid.NewGuid(), UploadJobStatus.Promoting, DateTimeOffset.UtcNow, null) with
        {
            PromotionMode = UploadPromotionMode.TagInPlace,
        };
        var service = new DefaultUploadPromotionService();
        var promoted = await service.PromoteBatchAsync(job, decorated, null, decorated, null, ct);

        promoted[0].DestinationReceipt.Should().Be(new StorageReceipt("quarantine/file-1", "ver-1"));
        appliedTags.Should().NotBeNull();
        appliedTags!["scan-verdict"].Should().Be("clean");
    }

    [Fact]
    public async Task UploadJobStore_ExposesSegregatedReaderWriterAndQueryRolesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        IUploadJobStore store = new InMemoryUploadJobStore();
        IUploadJobReader reader = store;
        IUploadJobWriter writer = store;
        IUploadJobQueryStore query = store;

        var now = DateTimeOffset.UtcNow;
        var job = CreateJob(Guid.NewGuid(), UploadJobStatus.PendingScan, now, now.AddMinutes(-1));
        await writer.CreateAsync(job, ct);

        (await reader.GetAsync(job.JobId, ct)).Should().NotBeNull();
        (await query.ListExpiredAsync(now, 10, ct)).Should().ContainSingle(j => j.JobId == job.JobId);
        (await query.FindByQuarantineObjectKeyAsync("quarantine/file-1", ct)).Should().NotBeNull();
    }

    private sealed class CapabilityForwardingUploadStorageDecorator(IUploadStorage inner)
        : IUploadStorage, IStorageCapabilityProvider
    {
        public Task<StorageReceipt> StoreAsync(
            ValidatedUpload file,
            Stream content,
            CancellationToken cancellationToken) => inner.StoreAsync(file, content, cancellationToken);

        public Task DeleteAsync(
            StorageReceipt receipt,
            CancellationToken cancellationToken) => inner.DeleteAsync(receipt, cancellationToken);

        public bool TryGetCapability<TCapability>(
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)]
            out TCapability? capability)
            where TCapability : class
        {
            capability = StorageCapabilityResolver.TryResolve<TCapability>(inner);
            return capability is not null;
        }
    }

    private static UploadJob CreateJob(
        Guid id,
        UploadJobStatus status,
        DateTimeOffset created,
        DateTimeOffset? expires) =>
        new()
        {
            JobId = id,
            OwnerId = "alice",
            Mode = UploadJobMode.DeferredWorker,
            Status = status,
            PipelineName = "default",
            QuarantineTargetName = "quarantine",
            DestinationTargetName = "final",
            Files =
            [
                new UploadJobFile(
                    new ValidatedUpload(
                        "k1",
                        new IncomingUpload("files", "doc.txt"),
                        "text/plain",
                        11,
                        ".txt",
                        Sha256: "abc123"),
                    new StorageReceipt("quarantine/file-1", "ver-1")),
            ],
            CreatedAtUtc = created,
            UpdatedAtUtc = created,
            ExpiresAtUtc = expires,
        };

    private sealed class InMemoryDualStorage : IUploadStorage, IDownloadStorage
    {
        private readonly Dictionary<string, (string? Version, byte[] Bytes)> _items = new(StringComparer.Ordinal);

        public List<StorageReceipt> DeletedReceipts { get; } = [];

        public void Seed(
            string id,
            string? version,
            byte[] bytes) => _items[id] = (version, bytes);

        public Task<StorageReceipt> StoreAsync(
            ValidatedUpload file,
            Stream content,
            CancellationToken cancellationToken)
        {
            using var ms = new MemoryStream();
            content.CopyTo(ms);
            _items[file.Key] = ("dest-v1", ms.ToArray());
            return Task.FromResult(new StorageReceipt(file.Key, "dest-v1"));
        }

        public Task DeleteAsync(
            StorageReceipt receipt,
            CancellationToken cancellationToken)
        {
            DeletedReceipts.Add(receipt);
            _items.Remove(receipt.Id);
            return Task.CompletedTask;
        }

        public Task<DownloadResult> OpenReadAsync(
            DownloadRequest request,
            CancellationToken cancellationToken)
        {
            var entry = _items[request.Id];
            if (request.IfMatch is not null && !string.Equals(request.IfMatch, entry.Version, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("ETag mismatch");
            }

            return Task.FromResult(
                new DownloadResult(
                    new MemoryStream(entry.Bytes, writable: false),
                    entry.Bytes.Length,
                    "application/octet-stream",
                    entry.Version));
        }
    }

    private sealed class FailingOnSecondStoreStorage : IUploadStorage
    {
        private int _storeCalls;

        public List<StorageReceipt> DeletedReceipts { get; } = [];

        public Task<StorageReceipt> StoreAsync(
            ValidatedUpload file,
            Stream content,
            CancellationToken cancellationToken)
        {
            _storeCalls++;
            if (_storeCalls == 2)
            {
                throw new InvalidOperationException("Simulated destination failure");
            }

            return Task.FromResult(new StorageReceipt($"dest-{_storeCalls}", "v1"));
        }

        public Task DeleteAsync(
            StorageReceipt receipt,
            CancellationToken cancellationToken)
        {
            DeletedReceipts.Add(receipt);
            return Task.CompletedTask;
        }
    }
}
