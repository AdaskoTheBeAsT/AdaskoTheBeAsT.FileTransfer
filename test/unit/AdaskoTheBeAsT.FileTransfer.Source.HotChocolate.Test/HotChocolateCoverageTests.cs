using System.Text;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Path = System.IO.Path;
using HotChocolate;
using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace AdaskoTheBeAsT.FileTransfer.Source.HotChocolate.Test;

public sealed class HotChocolateCoverageTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"ft-hc-cov-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task ExecutorCoversNegativeLengthNullLengthBlankFieldNameAndErrorFilterPassthroughAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var mimeMock = new Mock<IUploadMimeDetector>(MockBehavior.Strict);
        mimeMock.Setup(m => m.DetectResultAsync(It.IsAny<Stream>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((Stream _, string? _, CancellationToken _) =>
                ValueTask.FromResult(new UploadMimeDetectionResult("text/plain", ".txt", ExtensionMatchesMimeType: true)));
        var scanMock = new Mock<IUploadScanner>(MockBehavior.Strict);
        scanMock.SetupGet(s => s.MaximumFileBytes).Returns(1024);
        scanMock.Setup(s => s.ScanAsync(It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(ScanVerdict.Clean));

        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddDefaultPipeline(p => p
                .UseStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "stage") })
                .AllowMimeTypes("text/plain")
                .UseMimeDetector(_ => mimeMock.Object)
                .UseScanner(_ => scanMock.Object))
            .AddTarget("local", _ => new DirectoryUploadStorage(Path.Combine(_root, "store"))));

        using var sp = services.BuildServiceProvider(validateScopes: true);
        var executor = new HotChocolateUploadExecutor(sp);

        // 1. Negative declared length -> InvalidUpload
        var negFile = new Mock<IFile>(MockBehavior.Strict);
        negFile.SetupGet(f => f.Name).Returns("bad.txt");
        negFile.SetupGet(f => f.Length).Returns(-1);
        Func<Task> actNeg = () => executor.ExecuteAsync(
            negFile.Object,
            new HotChocolateUploadExecutionOptions { TargetName = "local" },
            cancellationToken: ct);
        (await actNeg.Should().ThrowExactlyAsync<UploadRejectedException>())
            .Which.Error.Should().Be(UploadError.InvalidUpload);

        // 2. Null declared length -> ResolveDeclaredLength returns null and upload succeeds
        var payload = Encoding.UTF8.GetBytes("unknown length");
        var unknownLenFile = new StreamFile("unknown.txt", () => new MemoryStream(payload, writable: false), length: null);
        var batch = await executor.ExecuteAsync(
            unknownLenFile,
            new HotChocolateUploadExecutionOptions { TargetName = "local" },
            cancellationToken: ct);
        batch.Files.Should().ContainSingle().Which.File.Length.Should().Be(payload.Length);

        // 3. Blank metadata field name -> InvalidUpload
        Func<Task> actBlankField = () => executor.ExecuteAsync(
            unknownLenFile,
            new HotChocolateUploadExecutionOptions
            {
                TargetName = "local",
                Fields = [new UploadField("   ", "v")],
            },
            cancellationToken: ct);
        (await actBlankField.Should().ThrowExactlyAsync<UploadRejectedException>())
            .Which.Error.Should().Be(UploadError.InvalidUpload);

        // 4. Error filter passthrough for non-UploadRejectedException
        var filter = new HotChocolateUploadErrorFilter();
        var plainError = ErrorBuilder.New().SetMessage("ordinary error").Build();
        filter.OnError(plainError).Should().BeSameAs(plainError);
    }

    [Fact]
    public async Task AddFileTransferUploadsValidatesMissingUploadTargetOnSchemaInitializationAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var mimeMock = new Mock<IUploadMimeDetector>(MockBehavior.Strict);
        var scanMock = new Mock<IUploadScanner>(MockBehavior.Strict);
        scanMock.SetupGet(s => s.MaximumFileBytes).Returns(1024);

        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddDefaultPipeline(p => p
                .UseStaging(new UploadStagingOptions { Directory = Path.Combine(_root, "stage2") })
                .AllowMimeTypes("text/plain")
                .UseMimeDetector(_ => mimeMock.Object)
                .UseScanner(_ => scanMock.Object))
            .AddHotChocolateUploads(o => o.TargetName = "missing-target"));
        services
            .AddGraphQLServer()
            .AddQueryType(d => d.Name("Query").Field("ping").Resolve("pong"))
            .AddFileTransferUploads();

        await using var sp = services.BuildServiceProvider();
        Func<Task> buildSchema = () => sp.GetRequestExecutorAsync(cancellationToken: ct).AsTask();
        await buildSchema.Should().ThrowExactlyAsync<InvalidOperationException>().WithMessage("*No upload target*");
    }
}
