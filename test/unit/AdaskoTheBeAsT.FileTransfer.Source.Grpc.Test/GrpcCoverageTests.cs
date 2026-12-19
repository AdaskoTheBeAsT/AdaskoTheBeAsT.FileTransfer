using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace AdaskoTheBeAsT.FileTransfer.Source.Grpc.Test;

public sealed class GrpcCoverageTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"ft-grpc-cov-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task GrpcUploadExecutorValidatesFieldCountFieldBytesAndNegativeDeclaredLengthAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var mimeMock = new Mock<IUploadMimeDetector>(MockBehavior.Strict);
        var scanMock = new Mock<IUploadScanner>(MockBehavior.Strict);
        scanMock.SetupGet(s => s.MaximumFileBytes).Returns(1024);

        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddDefaultPipeline(p => p
                .UseStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "stage") })
                .AllowMimeTypes("text/plain")
                .UseMimeDetector(_ => mimeMock.Object)
                .UseScanner(_ => scanMock.Object))
            .AddTarget("local", _ => new DirectoryUploadStorage(Path.Combine(_root, "store"))));

        using var sp = services.BuildServiceProvider(validateScopes: true);
        var executor = new GrpcUploadExecutor(sp);

        // 1. Too many fields
        var tooManyFields = new GrpcFrameAsyncStreamReader(
        [
            new GrpcUploadFrame { Field = new UploadField("a", "1") },
            new GrpcUploadFrame { Field = new UploadField("b", "2") },
        ]);
        Func<Task> actTooMany = () => executor.ExecuteAsync(
            tooManyFields,
            new GrpcUploadExecutionOptions
            {
                TargetName = "local",
                Limits = new UploadLimits { MaxFields = 1 },
            },
            static f => f,
            cancellationToken: ct);
        (await actTooMany.Should().ThrowExactlyAsync<UploadRejectedException>())
            .Which.Error.Should().Be(UploadError.InvalidUpload);

        // 2. Oversized field
        var oversizedField = new GrpcFrameAsyncStreamReader(
        [
            new GrpcUploadFrame { Field = new UploadField("key", "0123456789") },
        ]);
        Func<Task> actOversized = () => executor.ExecuteAsync(
            oversizedField,
            new GrpcUploadExecutionOptions
            {
                TargetName = "local",
                Limits = new UploadLimits { MaxFieldBytes = 4 },
            },
            static f => f,
            cancellationToken: ct);
        (await actOversized.Should().ThrowExactlyAsync<UploadRejectedException>())
            .Which.Error.Should().Be(UploadError.TooLarge);

        // 3. Negative declared length
        var negativeLength = new GrpcFrameAsyncStreamReader(
        [
            new GrpcUploadFrame
            {
                FileStart = new IncomingUpload("file", "neg.txt"),
                DeclaredLength = -5,
            },
        ]);
        Func<Task> actNegative = () => executor.ExecuteAsync(
            negativeLength,
            new GrpcUploadExecutionOptions { TargetName = "local" },
            static f => f,
            cancellationToken: ct);
        (await actNegative.Should().ThrowExactlyAsync<UploadRejectedException>())
            .Which.Error.Should().Be(UploadError.InvalidUpload);
    }

    [Fact]
    public void GrpcExtensionsValidateMissingUploadAndDownloadTargetsAndServiceSupportsTwoArgConstructor()
    {
        var mimeMock = new Mock<IUploadMimeDetector>(MockBehavior.Strict);
        var scanMock = new Mock<IUploadScanner>(MockBehavior.Strict);
        scanMock.SetupGet(s => s.MaximumFileBytes).Returns(1024);

        // Missing upload target
        var builder1 = WebApplication.CreateBuilder();
        builder1.Services.AddFileTransfer(ft => ft
            .AddGrpcUploadService(o =>
            {
                o.TargetName = "missing-target";
                o.AuthorizationPolicy = "upload";
            })
            .AddDefaultPipeline(p => p
                .UseStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "stage1") })
                .AllowMimeTypes("text/plain")
                .UseMimeDetector(_ => mimeMock.Object)
                .UseScanner(_ => scanMock.Object)));
        var app1 = builder1.Build();
        Action missingTarget = () => app1.MapGrpcValidatedUpload();
        missingTarget.Should().ThrowExactly<InvalidOperationException>().WithMessage("*No upload target*");

        // Missing download target
        var builder2 = WebApplication.CreateBuilder();
        builder2.Services.AddFileTransfer(ft => ft
            .AddGrpcUploadService(o =>
            {
                o.TargetName = "local";
                o.DownloadTargetName = "missing-download";
                o.AuthorizationPolicy = "upload";
            })
            .AddDefaultPipeline(p => p
                .UseStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "stage2") })
                .AllowMimeTypes("text/plain")
                .UseMimeDetector(_ => mimeMock.Object)
                .UseScanner(_ => scanMock.Object))
            .AddTarget("local", _ => new DirectoryUploadStorage(Path.Combine(_root, "store2"))));
        var app2 = builder2.Build();
        Action missingDownload = () => app2.MapGrpcValidatedUpload();
        missingDownload.Should().ThrowExactly<InvalidOperationException>().WithMessage("*No download target*");

        // 2-arg constructor of FileTransferGrpcService
        var execMock = new Mock<IGrpcUploadExecutor>(MockBehavior.Strict);
        var svc = new FileTransferGrpcService(execMock.Object, new GrpcUploadServiceOptions { TargetName = "local" });
        svc.Should().NotBeNull();
    }
}
