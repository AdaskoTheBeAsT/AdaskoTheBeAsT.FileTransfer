using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection.Test;

public sealed class UploadServiceCollectionExtensionsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"filetransfer-di-{Guid.NewGuid():N}");

    [Fact]
    public void NamedPipelinesResolveTheirOwnScannerAndAreSingletons()
    {
        var services = new ServiceCollection();
        var staging = new UploadStaging(new() { Directory = Path.Combine(_root, "staging") });
        var mime = new UploadMimePolicyOptions { AllowedMimeTypes = ["text/plain"] };
        services.AddUploads("small", staging, mime).AddUploads("large", staging, mime);
        services.AddKeyedSingleton<IUploadScanner>("small", new Scanner(1024));
        services.AddKeyedSingleton<IUploadScanner>("large", new Scanner(2048));
        services.AddKeyedSingleton<IUploadMimeDetector>("small", new Detector());
        services.AddKeyedSingleton<IUploadMimeDetector>("large", new Detector());

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var small = provider.GetRequiredKeyedService<UploadPipeline>("small");
        var large = provider.GetRequiredKeyedService<UploadPipeline>("large");

        provider.GetService<UploadPipeline>().Should().BeNull();
        provider.GetRequiredKeyedService<UploadPipeline>("small").Should().BeSameAs(small);
        large.Should().NotBeSameAs(small);
        small.EffectiveLimits(new()).MaxFileBytes.Should().Be(1024);
        large.EffectiveLimits(new()).MaxFileBytes.Should().Be(2048);
    }

    [Fact]
    public void MissingNamedScannerDoesNotUseTheDefaultScanner()
    {
        var services = new ServiceCollection();
        services.AddUploads(
            "named",
            new UploadStagingOptions { Directory = Path.Combine(_root, "staging") },
            new() { AllowedMimeTypes = ["text/plain"] });
        services.AddKeyedSingleton<IUploadMimeDetector>("named", new Detector());
        services.AddSingleton<IUploadScanner>(new Scanner(1024));
        using var provider = services.BuildServiceProvider();

        Action resolve = () => _ = provider.GetRequiredKeyedService<UploadPipeline>("named");

        resolve.Should().ThrowExactly<InvalidOperationException>().WithMessage("*IUploadScanner*");
    }

    [Fact]
    public void FluentBuilderWiresSharedStagingPipelinesAndTargets()
    {
        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddStaging("shared", new UploadStagingOptions { Directory = Path.Combine(_root, "shared") })
            .AddDefaultPipeline(p => p
                .UseStaging("shared")
                .AllowMimeTypes("text/plain")
                .UseMimeDetector(_ => new Detector())
                .UseScanner(_ => new Scanner(1024)))
            .AddPipeline(
                "large",
                p => p
                    .UseStaging("shared")
                    .AllowMimeTypes("application/pdf")
                    .UseMimeDetector<Detector>()
                    .UseScanner(_ => new Scanner(4096)))
            .AddPipeline(
                "isolated",
                p => p
                    .UseStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "isolated") })
                    .UseMimePolicy(new UploadMimePolicyOptions { AllowedMimeTypes = ["image/png"] })
                    .UseMimeDetector<Detector>()
                    .UseScanner(_ => new Scanner(2048)))
            .AddDirectoryTarget("disk", Path.Combine(_root, "final")));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var registry = provider.GetRequiredService<IFileTransferRegistry>();
        registry.Validate();

        registry.Stagings.Should().Contain("shared");
        registry.Pipelines.Keys.Should().Contain([FileTransferDefaults.DefaultPipelineName, "large", "isolated"]);
        registry.Targets.Should().Contain("disk");

        var defaultPipeline =
            provider.GetRequiredKeyedService<UploadPipeline>(FileTransferDefaults.DefaultPipelineName);
        var largePipeline = provider.GetRequiredKeyedService<UploadPipeline>("large");
        var isolatedPipeline = provider.GetRequiredKeyedService<UploadPipeline>("isolated");

        defaultPipeline.EffectiveLimits(new()).MaxFileBytes.Should().Be(1024);
        largePipeline.EffectiveLimits(new()).MaxFileBytes.Should().Be(4096);
        isolatedPipeline.EffectiveLimits(new()).MaxFileBytes.Should().Be(2048);

        var sharedStaging = provider.GetRequiredKeyedService<UploadStaging>("shared");
        sharedStaging.Should().NotBeNull();
        registry.Pipelines[FileTransferDefaults.DefaultPipelineName].SharedStagingName.Should().Be("shared");
        registry.Pipelines["large"].SharedStagingName.Should().Be("shared");
        registry.Pipelines["isolated"].SharedStagingName.Should().BeNull();

        provider.GetRequiredKeyedService<IUploadStorage>("disk").Should().BeOfType<DirectoryUploadStorage>();
    }

    [Fact]
    public void DuplicateRegistrationsThrowAcrossSingleOrMultipleAddFileTransferCalls()
    {
        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddStaging("shared", new UploadStagingOptions { Directory = Path.Combine(_root, "shared") })
            .AddPipeline(
                "docs",
                p => p
                    .UseStaging("shared")
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector<Detector>()
                    .UseScanner(_ => new Scanner(1024)))
            .AddDirectoryTarget("disk", Path.Combine(_root, "final")));

        Action duplicateStaging = () => services.AddFileTransfer(ft =>
            ft.AddStaging("shared", new UploadStagingOptions { Directory = Path.Combine(_root, "other") }));
        Action duplicatePipeline = () => services.AddFileTransfer(ft =>
            ft.AddPipeline(
                "docs",
                p => p
                    .UseStaging("shared")
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector<Detector>()
                    .UseScanner(_ => new Scanner(1024))));
        Action duplicateTarget = () => services.AddFileTransfer(ft =>
            ft.AddDirectoryTarget("disk", Path.Combine(_root, "other-final")));

        duplicateStaging.Should().ThrowExactly<InvalidOperationException>().WithMessage("*staging*'shared'*");
        duplicatePipeline.Should().ThrowExactly<InvalidOperationException>().WithMessage("*pipeline*'docs'*");
        duplicateTarget.Should().ThrowExactly<InvalidOperationException>().WithMessage("*target*'disk'*");
    }

    [Fact]
    public void ReplaceMethodsOverrideExistingRegistrationsCleanly()
    {
        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddStaging("shared", new UploadStagingOptions { Directory = Path.Combine(_root, "shared-a") })
            .AddPipeline(
                "docs",
                p => p
                    .UseStaging("shared")
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector<Detector>()
                    .UseScanner(_ => new Scanner(1024)))
            .AddDirectoryTarget("disk", Path.Combine(_root, "final-a")));

        services.AddFileTransfer(ft => ft
            .ReplaceStaging("shared", new UploadStagingOptions { Directory = Path.Combine(_root, "shared-b") })
            .ReplacePipeline(
                "docs",
                p => p
                    .UseStaging("shared")
                    .AllowMimeTypes("application/pdf")
                    .UseMimeDetector<Detector>()
                    .UseScanner(_ => new Scanner(8192)))
            .ReplaceTarget("disk", _ => new StubStorage()));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        provider.GetRequiredService<IFileTransferRegistry>().Validate();
        provider.GetRequiredKeyedService<UploadPipeline>("docs").EffectiveLimits(new()).MaxFileBytes.Should().Be(8192);
        provider.GetRequiredKeyedService<IUploadStorage>("disk").Should().BeOfType<StubStorage>();
    }

    [Theory]
    [InlineData("staging")]
    [InlineData("mime-policy")]
    [InlineData("mime-detector")]
    [InlineData("scanner")]
    public void IncompletePipelineConfigurationThrowsImmediately(string missingStage)
    {
        var services = new ServiceCollection();
        Action register = () => services.AddFileTransfer(ft => ft.AddPipeline(
            "docs",
            p =>
            {
                if (missingStage != "staging")
                {
                    p.UseStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "staging") });
                }

                if (missingStage != "mime-policy")
                {
                    p.AllowMimeTypes("text/plain");
                }

                if (missingStage != "mime-detector")
                {
                    p.UseMimeDetector<Detector>();
                }

                if (missingStage != "scanner")
                {
                    p.UseScanner(_ => new Scanner(1024));
                }
            }));

        register.Should().ThrowExactly<InvalidOperationException>().WithMessage("*'docs'*");
    }

    [Fact]
    public void UnknownSharedStagingNameFailsRegistryValidation()
    {
        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft.AddPipeline(
            "docs",
            p => p
                .UseStaging("missing-staging")
                .AllowMimeTypes("text/plain")
                .UseMimeDetector<Detector>()
                .UseScanner(_ => new Scanner(1024))));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var registry = provider.GetRequiredService<IFileTransferRegistry>();

        Action validateAll = () => registry.Validate();
        Action validateOne = () => registry.ValidatePipeline("docs");

        validateAll.Should().ThrowExactly<InvalidOperationException>().WithMessage("*missing-staging*");
        validateOne.Should().ThrowExactly<InvalidOperationException>().WithMessage("*missing-staging*");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class Detector : IUploadMimeDetector
    {
        public ValueTask<string?> DetectAsync(
            Stream source,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<string?>("text/plain");
    }

    private sealed class Scanner(long maximum) : IUploadScanner
    {
        public long MaximumFileBytes => maximum;

        public Task<ScanVerdict> ScanAsync(
            Stream source,
            long length,
            CancellationToken cancellationToken) =>
            Task.FromResult(ScanVerdict.Clean);
    }

    private sealed class StubStorage : IUploadStorage
    {
        public Task<StorageReceipt> StoreAsync(
            ValidatedUpload file,
            Stream source,
            CancellationToken cancellationToken) =>
            Task.FromResult(new StorageReceipt(file.Key));

        public Task DeleteAsync(
            StorageReceipt receipt,
            CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
