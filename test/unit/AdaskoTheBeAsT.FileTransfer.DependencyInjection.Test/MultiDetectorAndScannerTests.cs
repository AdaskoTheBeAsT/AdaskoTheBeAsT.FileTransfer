using System.Text;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection.Test;

public sealed class MultiDetectorAndScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"filetransfer-di-multi-{Guid.NewGuid():N}");

    [Fact]
    public async Task RegistersParallelDetectorsAndParallelScannersWithThreeFieldResultAndExtensionEnforcement()
    {
        using var detectorBarrier = new CountdownEvent(2);
        using var scannerBarrier = new CountdownEvent(2);

        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddStaging("shared", new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
            .AddPipeline(
                "multi",
                p => p
                    .UseStaging("shared")
                    .AllowMimeTypes("text/plain")
                    .RequireMimeExtensionMatch()
                    .AddMimeDetector(_ => new BarrierDetector(detectorBarrier, "text/plain"))
                    .AddMimeDetector(_ => new BarrierDetector(detectorBarrier, "text/plain"))
                    .UseParallelMimeDetectors()
                    .UseMimeDetectionStrategy(UploadMimeDetectionStrategy.Unanimous)
                    .AddScanner(_ => new BarrierScanner(scannerBarrier, 4096, ScanVerdict.Clean))
                    .AddScanner(_ => new BarrierScanner(scannerBarrier, 2048, ScanVerdict.Clean))
                    .UseParallelScanners())
            .AddDirectoryTarget("disk", Path.Combine(_root, "final")));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var pipeline = provider.GetRequiredKeyedService<UploadPipeline>("multi");
        var storage = provider.GetRequiredKeyedService<IUploadStorage>("disk");

        // Effective limit must be the minimum across both scanners.
        pipeline.EffectiveLimits(new()).MaxFileBytes.Should().Be(2048);

        var result = await pipeline.RunAsync(
            async (
                workspace,
                ct) =>
            {
                var (_, stream) = workspace.CreateFile(new IncomingUpload("files", "hello.txt"));
                await using (stream)
                {
                    await stream.WriteAsync(Encoding.UTF8.GetBytes("hello world"), ct);
                }

                return [];
            },
            storage,
            new UploadLimits(),
            cancellationToken: TestContext.Current.CancellationToken);

        var file = result.Files.Should().ContainSingle().Which.File;
        file.MimeType.Should().Be("text/plain");
        file.Extension.Should().Be(".txt");
        file.ExtensionMatchesMimeType.Should().BeTrue();
    }

    [Fact]
    public async Task RequireMimeExtensionMatchRejectsMismatchedExtensionOnBuiltPipeline()
    {
        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddPipeline(
                "strict",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
                    .AllowMimeTypes("application/pdf")
                    .RequireMimeExtensionMatch()
                    .UseMimeDetector(_ => new ConstantDetector("application/pdf"))
                    .UseScanner(_ => new ConstantScanner(1024, ScanVerdict.Clean)))
            .AddDirectoryTarget("disk", Path.Combine(_root, "final")));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var pipeline = provider.GetRequiredKeyedService<UploadPipeline>("strict");
        var storage = provider.GetRequiredKeyedService<IUploadStorage>("disk");

        Func<Task> act = () => pipeline.RunAsync(
            async (
                workspace,
                ct) =>
            {
                var (_, stream) = workspace.CreateFile(new IncomingUpload("files", "spoofed.txt"));
                await using (stream)
                {
                    await stream.WriteAsync("%PDF-1.7\n"u8.ToArray(), ct);
                }

                return [];
            },
            storage,
            new UploadLimits(),
            cancellationToken: TestContext.Current.CancellationToken);

        var rejected = await act.Should().ThrowExactlyAsync<UploadRejectedException>();
        rejected.Which.Error.Should().Be(UploadError.MimeNotAllowed);
    }

    [Fact]
    public void MixedLifetimesPropagateNarrowestLifetimeAndReplacePipelineCleansOldCompositeItems()
    {
        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddPipeline(
                "scoped-multi",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "s1") })
                    .AllowMimeTypes("text/plain")
                    .AddMimeDetector(_ => new ConstantDetector("text/plain"), ServiceLifetime.Singleton)
                    .AddMimeDetector(_ => new ConstantDetector("text/plain"), ServiceLifetime.Scoped)
                    .AddScanner(_ => new ConstantScanner(4096, ScanVerdict.Clean), ServiceLifetime.Singleton)
                    .AddScanner(_ => new ConstantScanner(1024, ScanVerdict.Clean), ServiceLifetime.Singleton))
            .AddPipeline(
                "transient-multi",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "s2") })
                    .AllowMimeTypes("text/plain")
                    .AddMimeDetector(_ => new ConstantDetector("text/plain"), ServiceLifetime.Singleton)
                    .AddScanner(_ => new ConstantScanner(4096, ScanVerdict.Clean), ServiceLifetime.Scoped)
                    .AddScanner(_ => new ConstantScanner(2048, ScanVerdict.Clean), ServiceLifetime.Transient)));

        // Replace scoped-multi with a single Singleton detector and scanner.
        services.AddFileTransfer(ft => ft
            .ReplacePipeline(
                "scoped-multi",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "s3") })
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector(_ => new ConstantDetector("text/plain"))
                    .UseScanner(_ => new ConstantScanner(8192, ScanVerdict.Clean))));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var registry = provider.GetRequiredService<IFileTransferRegistry>();
        registry.Pipelines["scoped-multi"].Lifetime.Should().Be(ServiceLifetime.Singleton);
        registry.Pipelines["transient-multi"].Lifetime.Should().Be(ServiceLifetime.Transient);

        provider.GetRequiredKeyedService<UploadPipeline>("scoped-multi")
            .EffectiveLimits(new()).MaxFileBytes.Should().Be(8192);

        using var scope = provider.CreateScope();
        var t1 = scope.ServiceProvider.GetRequiredKeyedService<UploadPipeline>("transient-multi");
        var t2 = scope.ServiceProvider.GetRequiredKeyedService<UploadPipeline>("transient-multi");
        t1.Should().NotBeSameAs(t2);
        t1.EffectiveLimits(new()).MaxFileBytes.Should().Be(2048);
    }

    [Fact]
    public void UseDetectorAndUseScannerReplaceEarlierAddRegistrations()
    {
        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddPipeline(
                "replace-chain",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
                    .AllowMimeTypes("text/plain")
                    .AddMimeDetector(_ => new ConstantDetector("image/png"))
                    .UseMimeDetector(_ => new ConstantDetector("text/plain"))
                    .AddScanner(_ => new ConstantScanner(512, ScanVerdict.Infected))
                    .UseScanner(_ => new ConstantScanner(4096, ScanVerdict.Clean))));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        provider.GetRequiredKeyedService<UploadPipeline>("replace-chain")
            .EffectiveLimits(new()).MaxFileBytes.Should().Be(4096);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class ConstantDetector(string mimeType) : IUploadMimeDetector
    {
        public ValueTask<string?> DetectAsync(
            Stream source,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<string?>(mimeType);
    }

    private sealed class BarrierDetector(
        CountdownEvent barrier,
        string mimeType) : IUploadMimeDetector
    {
        public ValueTask<string?> DetectAsync(
            Stream source,
            CancellationToken cancellationToken)
        {
            barrier.Signal();
            barrier.Wait(TimeSpan.FromSeconds(5), cancellationToken).Should().BeTrue();
            return ValueTask.FromResult<string?>(mimeType);
        }
    }

    private sealed class ConstantScanner(
        long maximum,
        ScanVerdict verdict) : IUploadScanner
    {
        public long MaximumFileBytes => maximum;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(verdict);
    }

    private sealed class BarrierScanner(
        CountdownEvent barrier,
        long maximum,
        ScanVerdict verdict) : IUploadScanner
    {
        public long MaximumFileBytes => maximum;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken)
        {
            barrier.Signal();
            barrier.Wait(TimeSpan.FromSeconds(5), cancellationToken).Should().BeTrue();
            return Task.FromResult(verdict);
        }
    }
}
