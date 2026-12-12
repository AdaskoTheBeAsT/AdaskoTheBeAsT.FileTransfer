using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.FileTransfer.Test;

public sealed class StagedScanSha256AndTelemetryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ft-p31-{Guid.NewGuid():N}");

    public StagedScanSha256AndTelemetryTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task UploadPipeline_ComputesIncrementalSha256_AndInvokesStagedScannerFastPathAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var payload = Encoding.UTF8.GetBytes("AdaskoTheBeAsT.FileTransfer Phase 3.1 staged fast path payload!");
        var expectedSha256 = Convert.ToHexStringLower(SHA256.HashData(payload));

        var staging = new UploadStaging(
            new UploadStagingOptions
            {
                Directory = Path.Combine(_root, "staging"),
                ComputeSha256 = true,
            });
        var mimePolicy = new UploadMimePolicy(
            new FixedMimeDetector("text/plain"),
            new UploadMimePolicyOptions { AllowedMimeTypes = ["text/plain"] });
        var stagedScanner = new RecordingStagedScanner(ScanVerdict.Clean);
        var pipeline = new UploadPipeline(staging, mimePolicy, stagedScanner);
        var storage = new MemoryUploadStorage();

        var activities = new List<Activity>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == FileTransferTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activities.Add,
        };
        ActivitySource.AddActivityListener(activityListener);

        long scansRecorded = 0;
        long bytesRecorded = 0;
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (
            instrument,
            listener) =>
        {
            if (instrument.Meter.Name == FileTransferTelemetry.MeterName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((
            instrument,
            measurement,
            _,
            _) =>
        {
            if (instrument.Name == "filetransfer.scans.completed")
            {
                Interlocked.Add(ref scansRecorded, measurement);
            }
            else if (instrument.Name == "filetransfer.uploads.bytes")
            {
                Interlocked.Add(ref bytesRecorded, measurement);
            }
        });
        meterListener.Start();

        var result = await pipeline.RunAsync(
            async (
                workspace,
                token) =>
            {
                var (_, writer) = workspace.CreateFile(new IncomingUpload("file", "note.txt"));
                await using (writer.ConfigureAwait(false))
                {
                    await writer.WriteAsync(payload.AsMemory(0, 17), token).ConfigureAwait(false);
                    await writer.WriteAsync(payload.AsMemory(17), token).ConfigureAwait(false);
                }

                return [];
            },
            storage,
            new UploadLimits
            {
                MaxFileBytes = 1024 * 1024,
                MaxBatchBytes = 1024 * 1024
            },
            cancellationToken: ct);

        result.Files.Should().ContainSingle();
        result.Files[0].File.Sha256.Should().Be(expectedSha256);

        stagedScanner.StagedCalls.Should().ContainSingle();
        stagedScanner.StreamCalls.Should().Be(0);
        var scannedFile = stagedScanner.StagedCalls[0];
        scannedFile.Length.Should().Be(payload.Length);
        scannedFile.Sha256Hex.Should().Be(expectedSha256);
        scannedFile.RelativePath.Should().Contain("/");
        scannedFile.RelativePath.Should().NotContain("\\");

        activities.Should().Contain(a => a.DisplayName == "FileTransfer.UploadPipeline.Run");
        Volatile.Read(ref scansRecorded).Should().BeGreaterThanOrEqualTo(1);
        Volatile.Read(ref bytesRecorded).Should().BeGreaterThanOrEqualTo(payload.Length);
    }

    [Fact]
    public async Task UploadStaging_WhenComputeSha256Disabled_LeavesSha256NullAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var staging = new UploadStaging(
            new UploadStagingOptions
            {
                Directory = Path.Combine(_root, "staging-nohash"),
                ComputeSha256 = false,
            });
        var mimePolicy = new UploadMimePolicy(
            new FixedMimeDetector("text/plain"),
            new UploadMimePolicyOptions { AllowedMimeTypes = ["text/plain"] });
        var pipeline = new UploadPipeline(staging, mimePolicy, new StreamOnlyScanner(ScanVerdict.Clean));
        var storage = new MemoryUploadStorage();

        var result = await pipeline.RunAsync(
            async (
                workspace,
                token) =>
            {
                var (_, writer) = workspace.CreateFile(new IncomingUpload("file", "a.txt"));
                await using (writer.ConfigureAwait(false))
                {
                    await writer.WriteAsync("hello"u8.ToArray(), token).ConfigureAwait(false);
                }

                return [];
            },
            storage,
            new UploadLimits
            {
                MaxFileBytes = 1024,
                MaxBatchBytes = 1024
            },
            cancellationToken: ct);

        result.Files.Should().ContainSingle();
        result.Files[0].File.Sha256.Should().BeNull();
    }

    [Fact]
    public async Task CompositeUploadScanner_StagedFastPath_MixesStagedAndStreamScannersInParallelAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var filePath = Path.Combine(_root, "staged-sample.bin");
        var data = "mixed-composite-staged-content"u8.ToArray();
        await File.WriteAllBytesAsync(filePath, data, ct);

        var stagedScanner = new RecordingStagedScanner(ScanVerdict.Clean);
        var streamScanner = new StreamOnlyScanner(ScanVerdict.Clean);
        var composite = new CompositeUploadScanner(
            [stagedScanner, streamScanner],
            new CompositeUploadScannerOptions { ExecutionMode = UploadExecutionMode.Parallel });

        var verdict = await composite.ScanStagedFileAsync(
            new StagedScanFile("k1", filePath, "upload-abc/k1", data.Length, null),
            ct);

        verdict.Should().Be(ScanVerdict.Clean);
        stagedScanner.StagedCalls.Should().ContainSingle();
        streamScanner.StreamCalls.Should().Be(1);
    }

    private sealed class FixedMimeDetector(string mimeType) : IUploadMimeDetector
    {
        public ValueTask<string?> DetectAsync(
            Stream source,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<string?>(mimeType);
    }

    private sealed class RecordingStagedScanner(ScanVerdict verdict) : IStagedUploadScanner
    {
        public List<StagedScanFile> StagedCalls { get; } = [];
        public int StreamCalls { get; private set; }
        public long MaximumFileBytes => 10 * 1024 * 1024;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken)
        {
            StreamCalls++;
            return Task.FromResult(verdict);
        }

        public Task<ScanVerdict> ScanStagedFileAsync(
            StagedScanFile file,
            CancellationToken cancellationToken)
        {
            StagedCalls.Add(file);
            return Task.FromResult(verdict);
        }
    }

    private sealed class StreamOnlyScanner(ScanVerdict verdict) : IUploadScanner
    {
        public int StreamCalls { get; private set; }
        public long MaximumFileBytes => 10 * 1024 * 1024;

        public async Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken)
        {
            StreamCalls++;
            var buffer = new byte[length];
            await source.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
            return verdict;
        }
    }

    private sealed class MemoryUploadStorage : IUploadStorage
    {
        public Task<StorageReceipt> StoreAsync(
            ValidatedUpload file,
            Stream source,
            CancellationToken cancellationToken) =>
            Task.FromResult(new StorageReceipt(file.Key, "v1"));

        public Task DeleteAsync(
            StorageReceipt receipt,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
