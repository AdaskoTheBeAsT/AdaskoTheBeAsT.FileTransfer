using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection.Test;

public sealed class CompositeStorageBuilderTests
{
    private static readonly byte[] SampleData = "%PDF-1.7\nDI composite storage test\n"u8.ToArray();

    [Fact]
    public async Task AddCompositeTarget_UploadAndFailoverDownload_StoresInParallelAndFailsOverDownload()
    {
        var token = TestContext.Current.CancellationToken;
        var dirA = Path.Combine(Path.GetTempPath(), "ft-di-a-" + Guid.NewGuid().ToString("N"));
        var dirB = Path.Combine(Path.GetTempPath(), "ft-di-b-" + Guid.NewGuid().ToString("N"));
        var dirArchive = Path.Combine(Path.GetTempPath(), "ft-di-arch-" + Guid.NewGuid().ToString("N"));
        try
        {
            var services = new ServiceCollection();
            services.AddFileTransfer(ft => ft
                .AddDirectoryTarget("disk-a", dirA)
                .AddDirectoryTarget("disk-b", dirB)
                .AddDirectoryUploadTarget("archive-only", dirArchive)
                .AddCompositeTarget(
                    "multi-ha",
                    c => c
                        .AddTarget("disk-a", isPrimary: true)
                        .AddTarget("disk-b")
                        .AddUploadOnlyTarget("archive-only")
                        .UseParallelExecution()
                        .UseAllMustSucceed()
                        .ConfigureDownloadFailover(f => f.FailoverOn(
                            DownloadError.Unavailable,
                            DownloadError.NotFound))));

            await using var provider =
                services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            provider.GetRequiredService<IFileTransferRegistry>().Validate();

            var upload = provider.GetRequiredKeyedService<IUploadStorage>("multi-ha");
            var download = provider.GetRequiredKeyedService<IDownloadStorage>("multi-ha");

            upload.Should().BeOfType<CompositeUploadStorage>();
            download.Should().BeOfType<CompositeDownloadStorage>();
            ((CompositeDownloadStorage)download).Targets.Select(t => t.Name).Should().Equal("disk-a", "disk-b");

            var key = Guid.NewGuid().ToString("N");
            var file = new ValidatedUpload(
                key,
                new IncomingUpload("file", "a.pdf"),
                "application/pdf",
                SampleData.Length);
            using var ms = new MemoryStream(SampleData, writable: false);
            var receipt = await upload.StoreAsync(file, ms, token);

            receipt.Targets.Should().HaveCount(3);
            File.ReadAllBytes(Path.Combine(dirA, key)).Should().Equal(SampleData);
            File.ReadAllBytes(Path.Combine(dirB, key)).Should().Equal(SampleData);
            File.ReadAllBytes(Path.Combine(dirArchive, key)).Should().Equal(SampleData);

            // Simulate primary file loss -> failover seamlessly reads from disk-b.
            File.Delete(Path.Combine(dirA, key));

            await using var downloaded = await download.OpenReadAsync(receipt, cancellationToken: token);
            downloaded.TargetName.Should().Be("disk-b");
            using var outMs = new MemoryStream();
            await downloaded.Content.CopyToAsync(outMs, token);
            outMs.ToArray().Should().Equal(SampleData);
        }
        finally
        {
            if (Directory.Exists(dirA))
                Directory.Delete(dirA, recursive: true);
            if (Directory.Exists(dirB))
                Directory.Delete(dirB, recursive: true);
            if (Directory.Exists(dirArchive))
                Directory.Delete(dirArchive, recursive: true);
        }
    }

    [Fact]
    public void AddCompositeTarget_UseUploadOnly_DoesNotRegisterDownloadStorageAndReplaceSwitchesModesCleanly()
    {
        var dirA = Path.Combine(Path.GetTempPath(), "ft-di-uo-a-" + Guid.NewGuid().ToString("N"));
        var dirB = Path.Combine(Path.GetTempPath(), "ft-di-uo-b-" + Guid.NewGuid().ToString("N"));
        try
        {
            var services = new ServiceCollection();
            services.AddFileTransfer(ft => ft
                .AddDirectoryTarget("a", dirA)
                .AddDirectoryTarget("b", dirB)
                .AddCompositeTarget(
                    "store",
                    c => c
                        .AddTarget("a", isPrimary: true)
                        .AddTarget("b")
                        .UseUploadOnly()
                        .UsePrimaryRequired()));

            using (var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true }))
            {
                provider.GetRequiredKeyedService<IUploadStorage>("store").Should().BeOfType<CompositeUploadStorage>();
                provider.GetKeyedService<IDownloadStorage>("store").Should().BeNull();
                var reg = provider.GetRequiredService<IFileTransferRegistry>();
                reg.Targets.Should().Contain("store");
                reg.DownloadTargets.Should().NotContain("store");
            }

            // Replace with UploadAndFailoverDownload -> now IDownloadStorage is registered.
            services.AddFileTransfer(ft => ft.ReplaceCompositeTarget(
                "store",
                c => c
                    .AddTarget("a", isPrimary: true)
                    .AddTarget("b")
                    .EnableFailoverDownload()
                    .UseQuorum(2)));

            using (var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true }))
            {
                var up = provider.GetRequiredKeyedService<IUploadStorage>("store").Should()
                    .BeOfType<CompositeUploadStorage>().Which;
                up.WritePolicy.Should().Be(UploadStorageWritePolicy.Quorum);
                up.RequiredSuccessCount.Should().Be(2);
                provider.GetRequiredKeyedService<IDownloadStorage>("store").Should()
                    .BeOfType<CompositeDownloadStorage>();
            }

            // Switch back to UploadOnly via ReplaceCompositeTarget -> removes prior IDownloadStorage.
            services.AddFileTransfer(ft => ft.ReplaceCompositeTarget(
                "store",
                c => c
                    .AddTarget("a")
                    .AddTarget("b")
                    .UseMode(CompositeStorageMode.UploadOnly)));

            using (var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true }))
            {
                provider.GetKeyedService<IDownloadStorage>("store").Should().BeNull();
                provider.GetRequiredService<IFileTransferRegistry>().DownloadTargets.Should().NotContain("store");
            }
        }
        finally
        {
            if (Directory.Exists(dirA))
                Directory.Delete(dirA, recursive: true);
            if (Directory.Exists(dirB))
                Directory.Delete(dirB, recursive: true);
        }
    }

    [Fact]
    public void CompositeTargets_PropagateScopedLifetimeAndValidateMissingReferences()
    {
        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddTarget("scoped-a", _ => new DummyUploadStorage("a"), ServiceLifetime.Scoped)
            .AddTarget("singleton-b", _ => new DummyUploadStorage("b"), ServiceLifetime.Singleton)
            .AddCompositeUploadTarget(
                "mixed",
                c => c
                    .AddTarget("scoped-a", isPrimary: true)
                    .AddTarget("singleton-b")
                    .UseParallelExecution()));

        using (var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true }))
        {
            // Resolving from root fails under ValidateScopes because composite inherited Scoped lifetime.
            var rootAct = () => provider.GetRequiredKeyedService<IUploadStorage>("mixed");
            rootAct.Should().Throw<InvalidOperationException>();

            using var scope = provider.CreateScope();
            scope.ServiceProvider.GetRequiredKeyedService<IUploadStorage>("mixed").Should()
                .BeOfType<CompositeUploadStorage>();
        }

        var broken = new ServiceCollection();
        broken.AddFileTransfer(ft => ft
            .AddCompositeUploadTarget("bad", c => c.AddTarget("does-not-exist")));
        using var brokenProvider = broken.BuildServiceProvider();
        var validateAct = () => brokenProvider.GetRequiredService<IFileTransferRegistry>().Validate();
        validateAct.Should().Throw<InvalidOperationException>().WithMessage("*does-not-exist*");
    }

    [Fact]
    public async Task AddCompositeDownloadTarget_StandaloneFailoverWorksWithInlineFactories()
    {
        var token = TestContext.Current.CancellationToken;
        var dirA = Path.Combine(Path.GetTempPath(), "ft-di-dl-a-" + Guid.NewGuid().ToString("N"));
        var dirB = Path.Combine(Path.GetTempPath(), "ft-di-dl-b-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dirA);
            Directory.CreateDirectory(dirB);
            var key = Guid.NewGuid().ToString("N");
            await File.WriteAllBytesAsync(Path.Combine(dirB, key), SampleData, token);

            var services = new ServiceCollection();
            services.AddFileTransfer(ft => ft
                .AddCompositeDownloadTarget(
                    "read-ha",
                    c => c
                        .AddTarget("primary", _ => new DirectoryDownloadStorage(dirA))
                        .AddTarget("secondary", _ => new DirectoryDownloadStorage(dirB))));

            await using var provider =
                services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            var download = provider.GetRequiredKeyedService<IDownloadStorage>("read-ha");
            await using var result = await download.OpenReadAsync(key, cancellationToken: token);
            result.TargetName.Should().Be("secondary");
        }
        finally
        {
            if (Directory.Exists(dirA))
                Directory.Delete(dirA, recursive: true);
            if (Directory.Exists(dirB))
                Directory.Delete(dirB, recursive: true);
        }
    }

    private sealed class DummyUploadStorage(string id) : IUploadStorage
    {
        public Task<StorageReceipt> StoreAsync(
            ValidatedUpload file,
            Stream source,
            CancellationToken cancellationToken) =>
            Task.FromResult(new StorageReceipt(id));

        public Task DeleteAsync(
            StorageReceipt receipt,
            CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
