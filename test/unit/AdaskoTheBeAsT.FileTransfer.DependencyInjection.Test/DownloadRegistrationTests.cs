using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection.Test;

public sealed class DownloadRegistrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"filetransfer-di-dl-{Guid.NewGuid():N}");

    [Fact]
    public void UploadAndDownloadTargetsAreRegisteredIndependentlyAndShorthandRegistersBoth()
    {
        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddDirectoryUploadTarget("upload-only", Path.Combine(_root, "up"))
            .AddDirectoryDownloadTarget("download-only", Path.Combine(_root, "down"))
            .AddDirectoryTarget("both", Path.Combine(_root, "both"))
            .AddDirectoryUploadTarget("split-same-name", Path.Combine(_root, "split-up"))
            .AddDirectoryDownloadTarget("split-same-name", Path.Combine(_root, "split-down")));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var registry = provider.GetRequiredService<IFileTransferRegistry>();

        registry.Targets.Should().Contain(["upload-only", "both", "split-same-name"]);
        registry.Targets.Should().NotContain("download-only");

        registry.DownloadTargets.Should().Contain(["download-only", "both", "split-same-name"]);
        registry.DownloadTargets.Should().NotContain("upload-only");

        provider.GetRequiredKeyedService<IUploadStorage>("upload-only").Should().BeOfType<DirectoryUploadStorage>();
        provider.GetKeyedService<IDownloadStorage>("upload-only").Should().BeNull();

        provider.GetRequiredKeyedService<IDownloadStorage>("download-only").Should()
            .BeOfType<DirectoryDownloadStorage>();
        provider.GetKeyedService<IUploadStorage>("download-only").Should().BeNull();

        provider.GetRequiredKeyedService<IUploadStorage>("both").Should().BeOfType<DirectoryUploadStorage>();
        provider.GetRequiredKeyedService<IDownloadStorage>("both").Should().BeOfType<DirectoryDownloadStorage>();

        provider.GetRequiredKeyedService<IUploadStorage>("split-same-name").Should().BeOfType<DirectoryUploadStorage>();
        provider.GetRequiredKeyedService<IDownloadStorage>("split-same-name").Should()
            .BeOfType<DirectoryDownloadStorage>();
    }

    [Fact]
    public void DuplicateDownloadTargetThrowsAndReplaceOverrides()
    {
        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft.AddDirectoryDownloadTarget("archive", Path.Combine(_root, "a")));

        Action duplicate = () => services.AddFileTransfer(ft =>
            ft.AddDirectoryDownloadTarget("archive", Path.Combine(_root, "b")));
        duplicate.Should().ThrowExactly<InvalidOperationException>().WithMessage("*download target*'archive'*");

        services.AddFileTransfer(ft => ft.ReplaceDownloadTarget("archive", _ => new StubDownloadStorage()));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        provider.GetRequiredKeyedService<IDownloadStorage>("archive").Should().BeOfType<StubDownloadStorage>();
    }

    [Fact]
    public void StandaloneAddDirectoryDownloadStorageRegistersKeyedService()
    {
        var services = new ServiceCollection();
        services.AddDirectoryDownloadStorage("files", Path.Combine(_root, "standalone"));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        provider.GetRequiredKeyedService<IDownloadStorage>("files").Should().BeOfType<DirectoryDownloadStorage>();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class StubDownloadStorage : IDownloadStorage
    {
        public Task<DownloadResult> OpenReadAsync(
            DownloadRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new DownloadResult(Stream.Null));
    }
}
