using AdaskoTheBeAsT.Storage.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection.Test;

public sealed class DependencyInjectionCoverageTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "ft-di-coverage-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void StorageBridgeBuilderExtensionsCoverStoreInstanceGenericFactoryReadTargetAndNamedTargetValidation()
    {
        var services = new ServiceCollection();
        var rwStore = new DummyReadWriteLayer0Storage();
        var bareStore = new Mock<IStorageStore>(MockBehavior.Strict);
        bareStore.SetupGet(s => s.StoreName).Returns("bare");

        Action invalidStore = () => services.AddFileTransfer(ft => ft.AddStorageTarget("bad", bareStore.Object));
        invalidStore.Should().ThrowExactly<ArgumentException>();

        Action neitherEnabled = () => services.AddFileTransfer(ft =>
            ft.AddNamedStorageTarget("none", enableUpload: false, enableDownload: false));
        neitherEnabled.Should().ThrowExactly<ArgumentException>();

        var readMock = new Mock<IReadStorage>(MockBehavior.Strict);
        var resolverMock = new Mock<IStorageStoreResolver>(MockBehavior.Strict);
        resolverMock.Setup(r => r.ResolveWrite("named-default")).Returns(rwStore);
        resolverMock.Setup(r => r.ResolveRead("named-default")).Returns(rwStore);

        services.AddSingleton(resolverMock.Object);
        services.AddFileTransfer(ft => ft
            .AddStorageTarget("inst", rwStore)
            .AddStorageTarget<DummyReadWriteLayer0Storage>("fact", _ => new DummyReadWriteLayer0Storage())
            .AddStorageReadTarget("read-only", _ => readMock.Object)
            .AddNamedStorageTarget("named-default"));

        using var sp = services.BuildServiceProvider(validateScopes: true);
        sp.GetRequiredKeyedService<IUploadStorage>("inst").Should().BeOfType<StorageUploadAdapter>();
        sp.GetRequiredKeyedService<IDownloadStorage>("inst").Should().BeOfType<StorageDownloadAdapter>();
        sp.GetRequiredKeyedService<IUploadStorage>("fact").Should().BeOfType<StorageUploadAdapter>();
        sp.GetRequiredKeyedService<IDownloadStorage>("fact").Should().BeOfType<StorageDownloadAdapter>();
        sp.GetRequiredKeyedService<IDownloadStorage>("read-only").Should().BeOfType<StorageDownloadAdapter>();
        sp.GetRequiredKeyedService<IUploadStorage>("named-default").Should().BeOfType<StorageUploadAdapter>();
        sp.GetRequiredKeyedService<IDownloadStorage>("named-default").Should().BeOfType<StorageDownloadAdapter>();

        // Null factory returns throw InvalidOperationException on resolution.
        var nullServices = new ServiceCollection();
        nullServices.AddFileTransfer(ft => ft
            .AddStorageTarget<DummyReadWriteLayer0Storage>("null-both", _ => null!)
            .AddStorageReadTarget("null-read", _ => null!));
        using var nullSp = nullServices.BuildServiceProvider();
        Action resolveNullBoth = () => _ = nullSp.GetRequiredKeyedService<IUploadStorage>("null-both");
        resolveNullBoth.Should().ThrowExactly<InvalidOperationException>();
        Action resolveNullRead = () => _ = nullSp.GetRequiredKeyedService<IDownloadStorage>("null-read");
        resolveNullRead.Should().ThrowExactly<InvalidOperationException>();
    }

    [Fact]
    public void CompositeStorageBuildersCoverTypedMembersOptionsValidationAndReplacements()
    {
        var services = new ServiceCollection();
        services.AddFileTransfer(ft =>
        {
            ft.AddCompositeUploadTarget("comp-up", b => b
                .AddTarget<DummyUploadStorage>("m1", isPrimary: true, lifetime: ServiceLifetime.Transient)
                .AddTarget("m2", _ => new DummyUploadStorage())
                .WithRollbackTimeout(TimeSpan.FromSeconds(5))
                .OnTargetFailure(_ => { })
                .ConfigureOptions(new CompositeUploadStorageOptions
                {
                    ExecutionMode = UploadExecutionMode.Parallel,
                    WritePolicy = UploadStorageWritePolicy.Quorum,
                    MinimumSucceededTargets = 1,
                    RollbackTimeout = TimeSpan.FromSeconds(3),
                }));

            ft.ReplaceCompositeUploadTarget("comp-up", b => b
                .AddTarget<DummyUploadStorage>("m1", isPrimary: true));

            ft.AddCompositeDownloadTarget("comp-dl", b => b
                .AddTarget<DummyDownloadStorage>("d1", lifetime: ServiceLifetime.Transient)
                .FailoverOnUnexpectedException(false)
                .OnFailover(_ => { })
                .ConfigureOptions(new CompositeDownloadStorageOptions
                {
                    FailoverErrors = new HashSet<DownloadError> { DownloadError.NotFound },
                    FailoverOnUnexpectedException = true,
                }));

            ft.ReplaceCompositeDownloadTarget("comp-dl", b => b
                .AddTarget<DummyDownloadStorage>("d1"));

            ft.AddCompositeTarget("comp-both", b => b
                .AddTarget("f1", _ => new DummyUploadStorage(), _ => new DummyDownloadStorage(), isPrimary: true)
                .AddTarget<DummyUploadStorage, DummyDownloadStorage>("t2")
                .AddUploadOnlyTarget<DummyUploadStorage>("u3")
                .UseExecutionMode(UploadExecutionMode.Parallel)
                .UseWritePolicy(UploadStorageWritePolicy.PrimaryRequired)
                .WithRollbackTimeout(TimeSpan.FromSeconds(4))
                .OnTargetFailure(_ => { })
                .ConfigureUploadOptions(new CompositeUploadStorageOptions
                {
                    ExecutionMode = UploadExecutionMode.Sequential,
                    WritePolicy = UploadStorageWritePolicy.PrimaryRequired,
                    RollbackTimeout = TimeSpan.FromSeconds(2),
                })
                .ConfigureDownloadOptions(new CompositeDownloadStorageOptions
                {
                    FailoverErrors = new HashSet<DownloadError> { DownloadError.NotFound, DownloadError.Unavailable },
                }));
        });

        using var sp = services.BuildServiceProvider(validateScopes: true);
        sp.GetRequiredKeyedService<IUploadStorage>("comp-up").Should().BeOfType<CompositeUploadStorage>();
        sp.GetRequiredKeyedService<IDownloadStorage>("comp-dl").Should().BeOfType<CompositeDownloadStorage>();
        sp.GetRequiredKeyedService<IUploadStorage>("comp-both").Should().BeOfType<CompositeUploadStorage>();
        sp.GetRequiredKeyedService<IDownloadStorage>("comp-both").Should().BeOfType<CompositeDownloadStorage>();

        // Validation edge cases across CompositeUploadTargetBuilder, CompositeDownloadTargetBuilder, and CompositeTargetBuilder.
        AssertCompositeValidationThrows(ft => ft.AddCompositeUploadTarget("e1", _ => { }), typeof(InvalidOperationException));
        AssertCompositeValidationThrows(ft => ft.AddCompositeUploadTarget("e2", b => b.AddTarget("e2")), typeof(InvalidOperationException));
        AssertCompositeValidationThrows(ft => ft.AddCompositeUploadTarget("e3", b => b.AddTarget("a").AddTarget("a")), typeof(InvalidOperationException));
        AssertCompositeValidationThrows(ft => ft.AddCompositeUploadTarget("e4", b => b.AddTarget("a", true).AddTarget("b", true)), typeof(InvalidOperationException));
        AssertCompositeValidationThrows(ft => ft.AddCompositeUploadTarget("e5", b => b.UseExecutionMode((UploadExecutionMode)99)), typeof(ArgumentOutOfRangeException));
        AssertCompositeValidationThrows(ft => ft.AddCompositeUploadTarget("e6", b => b.UseWritePolicy((UploadStorageWritePolicy)99)), typeof(ArgumentOutOfRangeException));
        AssertCompositeValidationThrows(ft => ft.AddCompositeUploadTarget("e7", b => b.WithRollbackTimeout(TimeSpan.Zero)), typeof(ArgumentOutOfRangeException));
        AssertCompositeValidationThrows(ft => ft.AddCompositeUploadTarget("e8", b => b.AddTarget("a").UseQuorum(2)), typeof(ArgumentOutOfRangeException));
        AssertCompositeValidationThrows(
            ft => ft.AddCompositeUploadTarget("e9", b => b.ConfigureOptions(new CompositeUploadStorageOptions { ExecutionMode = (UploadExecutionMode)99 })),
            typeof(ArgumentOutOfRangeException));
        AssertCompositeValidationThrows(
            ft => ft.AddCompositeUploadTarget("e10", b => b.ConfigureOptions(new CompositeUploadStorageOptions { WritePolicy = (UploadStorageWritePolicy)99 })),
            typeof(ArgumentOutOfRangeException));
        AssertCompositeValidationThrows(
            ft => ft.AddCompositeUploadTarget("e11", b => b.ConfigureOptions(new CompositeUploadStorageOptions { RollbackTimeout = TimeSpan.Zero })),
            typeof(ArgumentOutOfRangeException));
        AssertCompositeValidationThrows(
            ft => ft.AddCompositeUploadTarget("e12", b => b.ConfigureOptions(new CompositeUploadStorageOptions { MinimumSucceededTargets = 0 })),
            typeof(ArgumentOutOfRangeException));

        AssertCompositeValidationThrows(ft => ft.AddCompositeDownloadTarget("d1", _ => { }), typeof(InvalidOperationException));
        AssertCompositeValidationThrows(ft => ft.AddCompositeDownloadTarget("d2", b => b.AddTarget("d2")), typeof(InvalidOperationException));
        AssertCompositeValidationThrows(ft => ft.AddCompositeDownloadTarget("d3", b => b.AddTarget("a").AddTarget("a")), typeof(InvalidOperationException));
        AssertCompositeValidationThrows(ft => ft.AddCompositeDownloadTarget("d4", b => b.FailoverOn((DownloadError)99)), typeof(ArgumentOutOfRangeException));
        AssertCompositeValidationThrows(
            ft => ft.AddCompositeDownloadTarget("d5", b => b.ConfigureOptions(new CompositeDownloadStorageOptions { FailoverErrors = new HashSet<DownloadError> { (DownloadError)99 } })),
            typeof(ArgumentOutOfRangeException));

        AssertCompositeValidationThrows(ft => ft.AddCompositeTarget("c1", b => b.UseMode((CompositeStorageMode)99)), typeof(ArgumentOutOfRangeException));
        AssertCompositeValidationThrows(
            ft => ft.AddCompositeTarget("c2", b => b.AddUploadOnlyTarget<DummyUploadStorage>("u1")),
            typeof(InvalidOperationException));

        // Registry validation catches missing composite download target reference.
        var badRefServices = new ServiceCollection();
        badRefServices.AddFileTransfer(ft => ft.AddCompositeDownloadTarget("broken-dl", b => b.AddTarget("does-not-exist")));
        using var badSp = badRefServices.BuildServiceProvider();
        var reg = badSp.GetRequiredService<IFileTransferRegistry>();
        Action validate = () => reg.Validate();
        validate.Should().ThrowExactly<InvalidOperationException>().WithMessage("*does-not-exist*");
    }

    [Fact]
    public void FileTransferBuilderAndServiceCollectionExtensionsCoverTypedTargetsPipelinesAndValidation()
    {
        Directory.CreateDirectory(_root);
        var stagingOpts = new UploadStagingOptions
        {
            Directory = Path.Combine(_root, "stage"),
            ByteBudget = 4 * 1024 * 1024,
            MaxConcurrent = 2,
        };
        var explicitStaging = new UploadStaging(stagingOpts);

        var services = new ServiceCollection();
        services.AddDirectoryUploadStorage("disk-up", Path.Combine(_root, "disk-up"));

        services.AddFileTransfer(ft => ft
            .AddStaging("s1", stagingOpts)
            .ReplaceStaging("s1", _ => stagingOpts)
            .AddTarget<DummyUploadStorage>("t-up")
            .ReplaceTarget<DummyUploadStorage>("t-up", ServiceLifetime.Transient)
            .AddDownloadTarget<DummyDownloadStorage>("t-dl")
            .ReplaceDownloadTarget<DummyDownloadStorage>("t-dl", ServiceLifetime.Transient)
            .AddPipeline("p-factory", p => p
                .UseStaging(_ => stagingOpts)
                .UseMimePolicy(_ => new UploadMimePolicyOptions { AllowedMimeTypes = ["text/plain"] })
                .AddMimeDetector<DummyMimeDetector>()
                .ConfigureCompositeMimeDetector(new CompositeUploadMimeDetectorOptions
                {
                    ExecutionMode = UploadExecutionMode.Sequential,
                    Strategy = UploadMimeDetectionStrategy.Consensus,
                    NonSeekableInspectionBytes = 4096,
                })
                .UseScanner<DummyScanner>()
                .AddScanner<DummyScanner>()
                .UseScannerExecutionMode(UploadExecutionMode.Sequential)
                .ConfigureCompositeScanner(new CompositeUploadScannerOptions
                {
                    ExecutionMode = UploadExecutionMode.Parallel,
                    CancelOnFirstNonClean = true,
                }))
            .AddPipeline("p-inst", p => p
                .UseStaging(explicitStaging)
                .AllowMimeTypes("text/plain")
                .UseMimeDetector<DummyMimeDetector>()
                .UseScanner<DummyScanner>()));

        using var sp = services.BuildServiceProvider(validateScopes: true);
        sp.GetRequiredKeyedService<IUploadStorage>("disk-up").Should().BeOfType<DirectoryUploadStorage>();
        sp.GetRequiredKeyedService<UploadStaging>("s1").Should().NotBeNull();
        sp.GetRequiredKeyedService<IUploadStorage>("t-up").Should().BeOfType<DummyUploadStorage>();
        sp.GetRequiredKeyedService<IDownloadStorage>("t-dl").Should().BeOfType<DummyDownloadStorage>();
        sp.GetRequiredKeyedService<UploadPipeline>("p-factory").Should().NotBeNull();
        sp.GetRequiredKeyedService<UploadPipeline>("p-inst").Should().NotBeNull();

        // Pipeline builder validation errors
        AssertCompositeValidationThrows(
            ft => ft.AddTarget<DummyUploadStorage>("bad-life", (ServiceLifetime)99),
            typeof(ArgumentOutOfRangeException));
        AssertCompositeValidationThrows(
            ft => ft.AddPipeline("p-err1", p => p.UseMimeDetectorExecutionMode((UploadExecutionMode)99)),
            typeof(ArgumentOutOfRangeException));
        AssertCompositeValidationThrows(
            ft => ft.AddPipeline("p-err2", p => p.UseMimeDetectionStrategy((UploadMimeDetectionStrategy)99)),
            typeof(ArgumentOutOfRangeException));
        AssertCompositeValidationThrows(
            ft => ft.AddPipeline("p-err3", p => p.ConfigureCompositeMimeDetector(new CompositeUploadMimeDetectorOptions { ExecutionMode = (UploadExecutionMode)99 })),
            typeof(ArgumentOutOfRangeException));
        AssertCompositeValidationThrows(
            ft => ft.AddPipeline("p-err4", p => p.ConfigureCompositeMimeDetector(new CompositeUploadMimeDetectorOptions { Strategy = (UploadMimeDetectionStrategy)99 })),
            typeof(ArgumentOutOfRangeException));
        AssertCompositeValidationThrows(
            ft => ft.AddPipeline("p-err5", p => p.UseScannerExecutionMode((UploadExecutionMode)99)),
            typeof(ArgumentOutOfRangeException));
        AssertCompositeValidationThrows(
            ft => ft.AddPipeline("p-err6", p => p.ConfigureCompositeScanner(new CompositeUploadScannerOptions { ExecutionMode = (UploadExecutionMode)99 })),
            typeof(ArgumentOutOfRangeException));

        // Null factory returns on staging & MIME policy factories throw on resolve.
        var nullServices = new ServiceCollection();
        nullServices.AddFileTransfer(ft => ft
            .AddPipeline("p-null-stage", p => p
                .UseStaging((Func<IServiceProvider, UploadStagingOptions>)(_ => null!))
                .AllowMimeTypes("text/plain")
                .UseMimeDetector<DummyMimeDetector>()
                .UseScanner<DummyScanner>())
            .AddPipeline("p-null-mime", p => p
                .UseStaging(explicitStaging)
                .UseMimePolicy((Func<IServiceProvider, UploadMimePolicyOptions>)(_ => null!))
                .UseMimeDetector<DummyMimeDetector>()
                .UseScanner<DummyScanner>()));
        using var nullSp = nullServices.BuildServiceProvider();
        Action resolveNullStage = () => _ = nullSp.GetRequiredKeyedService<UploadPipeline>("p-null-stage");
        resolveNullStage.Should().ThrowExactly<InvalidOperationException>();
        Action resolveNullMime = () => _ = nullSp.GetRequiredKeyedService<UploadPipeline>("p-null-mime");
        resolveNullMime.Should().ThrowExactly<InvalidOperationException>();
    }

    private static void AssertCompositeValidationThrows(
        Action<IFileTransferBuilder> configure,
        Type expectedException)
    {
        var services = new ServiceCollection();
        Action act = () => services.AddFileTransfer(configure);
        act.Should().Throw<Exception>().Which.Should().BeOfType(expectedException);
    }
}
