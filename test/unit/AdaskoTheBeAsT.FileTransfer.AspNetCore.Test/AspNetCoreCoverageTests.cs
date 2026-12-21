using System.Security.Claims;
using System.Text;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Storage.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using Moq;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore.Test;

public sealed class AspNetCoreCoverageTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "ft-asp-cov-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task AsyncUploadContractsCoverDispatchersCancellationRegistryAndRuntimeServicesAsync()
    {
        var ct = TestContext.Current.CancellationToken;

        var unavailable = new UploadDispatcherUnavailableException(UploadJobMode.CloudAsync, "no cloud dispatcher");
        unavailable.Mode.Should().Be(UploadJobMode.CloudAsync);
        unavailable.Message.Should().Be("no cloud dispatcher");

        Action nullQueue = () => _ = new LocalQueueUploadJobDispatcher(null!);
        nullQueue.Should().ThrowExactly<ArgumentNullException>();

        var fullQueue = new Mock<IAsyncUploadQueueWriter>(MockBehavior.Strict);
        fullQueue.Setup(q => q.TryEnqueue(It.IsAny<Guid>())).Returns(false);
        var localDispatcher = new LocalQueueUploadJobDispatcher(fullQueue.Object);
        localDispatcher.Priority.Should().Be(100);
        localDispatcher.CanDispatch(UploadJobMode.DeferredWorker).Should().BeTrue();
        localDispatcher.CanDispatch(UploadJobMode.DirectToCloud).Should().BeTrue();
        localDispatcher.CanDispatch(UploadJobMode.CloudAsync).Should().BeFalse();

        var job = CreateSampleJob(UploadJobMode.DeferredWorker);
        Func<Task> enqueueFull = () => localDispatcher.DispatchAsync(job, ct);
        var busyEx = (await enqueueFull.Should().ThrowExactlyAsync<UploadRejectedException>()).Which;
        busyEx.Error.Should().Be(UploadError.Busy);

        var emptyAdapter = new ExternalAsyncScanDispatcherAdapter(externalDispatcher: null);
        emptyAdapter.Priority.Should().Be(200);
        emptyAdapter.CanDispatch(UploadJobMode.CloudAsync).Should().BeFalse();
        emptyAdapter.CanDispatch(UploadJobMode.DirectToCloud).Should().BeFalse();
        Func<Task> dispatchWithoutExternal = () => emptyAdapter.DispatchAsync(CreateSampleJob(UploadJobMode.CloudAsync), ct);
        (await dispatchWithoutExternal.Should().ThrowExactlyAsync<UploadDispatcherUnavailableException>())
            .Which.Mode.Should().Be(UploadJobMode.CloudAsync);

        var extMock = new Mock<IAsyncScanDispatcher>(MockBehavior.Strict);
        extMock.Setup(d => d.DispatchAsync(It.IsAny<UploadJob>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var activeAdapter = new ExternalAsyncScanDispatcherAdapter(extMock.Object);
        activeAdapter.CanDispatch(UploadJobMode.CloudAsync).Should().BeTrue();
        activeAdapter.CanDispatch(UploadJobMode.DirectToCloud).Should().BeTrue();
        activeAdapter.CanDispatch(UploadJobMode.DeferredWorker).Should().BeFalse();
        await activeAdapter.DispatchAsync(CreateSampleJob(UploadJobMode.CloudAsync), ct);

        var emptySelector = new DefaultUploadJobDispatcherSelector([]);
        emptySelector.CanDispatch(UploadJobMode.CloudAsync).Should().BeFalse();
        Func<Task> cloudMissing = () => emptySelector.DispatchAsync(CreateSampleJob(UploadJobMode.CloudAsync), ct);
        (await cloudMissing.Should().ThrowExactlyAsync<UploadDispatcherUnavailableException>())
            .Which.Message.Should().Contain("CloudAsync");

        Func<Task> deferredMissing = () => emptySelector.DispatchAsync(CreateSampleJob(UploadJobMode.DeferredWorker), ct);
        (await deferredMissing.Should().ThrowExactlyAsync<UploadDispatcherUnavailableException>())
            .Which.Message.Should().Contain("DeferredWorker");

        var defaults = DefaultUploadJobRuntimeServices.Default;
        defaults.QuarantineCleanup.Should().NotBeNull();
        defaults.EventNotifier.Should().NotBeNull();
        defaults.ProgressNotifier.Should().BeNull();
        defaults.TimeProvider.Should().BeSameAs(TimeProvider.System);

        var services = new ServiceCollection();
        services.AddAsyncUploadProcessing();
        using var sp = services.BuildServiceProvider(validateScopes: true);
        var registry = sp.GetRequiredService<IUploadJobCancellationRegistry>();
        registry.TryCancel(Guid.NewGuid()).Should().BeFalse();

        var jobId = Guid.NewGuid();
        var cts = registry.Register(jobId, ct);
        cts.Dispose();
        registry.TryCancel(jobId).Should().BeFalse();
        registry.Unregister(jobId, cts);
    }

    [Fact]
    public async Task UploadJobHttpMapperInvalidRouteIdAndBlankStatusTemplateAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ConfigureMinimalPipeline(ft
            .AddAspNetCoreEndpoints()
            .AddAsyncUploadProcessing()
            .AddSource<NoOpHttpUploadSource>("noop")
            .AddTarget("q", _ => CreateUploadStorageMock())
            .AddTarget("d", _ => CreateUploadStorageMock())));

        using var sp = services.BuildServiceProvider(validateScopes: true);
        var executor = sp.GetRequiredService<IAsyncUploadExecutor>();

        var badRouteContext = CreateAuthenticatedContext(sp, "alice");
        badRouteContext.Request.RouteValues["jobId"] = "not-a-guid";
        var statusResult = await executor.GetStatusAsync(badRouteContext, "jobId", ct);
        ((IStatusCodeHttpResult)statusResult).StatusCode.Should().Be(StatusCodes.Status400BadRequest);

        var cancelResult = await executor.CancelAsync(badRouteContext, "jobId", ct);
        ((IStatusCodeHttpResult)cancelResult).StatusCode.Should().Be(StatusCodes.Status400BadRequest);

        var acceptContext = CreateAuthenticatedContext(sp, "alice");
        var uploadId = Guid.NewGuid();
        acceptContext.Request.Headers["X-Upload-Id"] = uploadId.ToString("D");
        var options = new AsyncUploadEndpointOptions
        {
            SourceName = "noop",
            QuarantineTargetName = "q",
            DestinationTargetName = "d",
            AuthorizationPolicy = "policy",
            StatusUrlTemplate = "   ",
        };
        var acceptResult = await executor.ExecuteAsync(acceptContext, options, ct);
        ((IStatusCodeHttpResult)acceptResult).StatusCode.Should().Be(StatusCodes.Status202Accepted);
        ((IValueHttpResult)acceptResult).Value.Should().BeOfType<AsyncUploadAcceptedResponse>().Which.StatusUrl.Should().Be($"/uploads/status/{uploadId:D}");
    }

    [Fact]
    public void UploadEndpointsValidateRegistrationsActionOverloadsAndDownloadErrorMapping()
    {
        var bareBuilder = WebApplication.CreateBuilder();
        using (var bareApp = bareBuilder.Build())
        {
            Action missingUploadServices = () => bareApp.MapValidatedUpload(
                "/u",
                o =>
                {
                    o.SourceName = "s";
                    o.TargetName = "t";
                    o.AuthorizationPolicy = "p";
                });
            missingUploadServices.Should().ThrowExactly<InvalidOperationException>()
                .WithMessage("*AddAspNetCoreEndpoints*");

            Action missingDownloadServices = () => bareApp.MapFileDownload(
                "/d/{id}",
                o =>
                {
                    o.TargetName = "t";
                    o.AuthorizationPolicy = "p";
                });
            missingDownloadServices.Should().ThrowExactly<InvalidOperationException>()
                .WithMessage("*AddAspNetCoreEndpoints*");

            Action missingAsyncServices = () => bareApp.MapAsyncValidatedUpload(
                "/a",
                o =>
                {
                    o.SourceName = "s";
                    o.QuarantineTargetName = "q";
                    o.DestinationTargetName = "d";
                    o.AuthorizationPolicy = "p";
                });
            missingAsyncServices.Should().ThrowExactly<InvalidOperationException>()
                .WithMessage("*AddAsyncUploadProcessing*");
        }

        var partialBuilder = WebApplication.CreateBuilder();
        partialBuilder.Services.AddFileTransfer(ft => ConfigureMinimalPipeline(ft
            .AddAspNetCoreEndpoints()
            .AddAsyncUploadProcessing()
            .AddSource<NoOpHttpUploadSource>("noop")
            .AddTarget("t", _ => CreateUploadStorageMock())));
        partialBuilder.Services.AddKeyedSingleton<IDownloadStorage>("dl", (_, _) => CreateDownloadStorageMock());

        using (var app = partialBuilder.Build())
        {
            Action missingAsyncTarget = () => app.MapAsyncValidatedUpload(
                "/async-missing",
                o =>
                {
                    o.SourceName = "noop";
                    o.QuarantineTargetName = "missing-q";
                    o.DestinationTargetName = "t";
                    o.AuthorizationPolicy = "p";
                });
            missingAsyncTarget.Should().ThrowExactly<InvalidOperationException>()
                .WithMessage("*missing-q*");

            app.MapValidatedUpload(
                "/u",
                o =>
                {
                    o.SourceName = "noop";
                    o.TargetName = "t";
                    o.AuthorizationPolicy = "p";
                }).Should().NotBeNull();

            app.MapFileDownload(
                "/d/{id}",
                o =>
                {
                    o.TargetName = "dl";
                    o.AuthorizationPolicy = "p";
                }).Should().NotBeNull();

            app.MapAsyncValidatedUpload(
                "/a",
                o =>
                {
                    o.SourceName = "noop";
                    o.QuarantineTargetName = "t";
                    o.DestinationTargetName = "t";
                    o.AuthorizationPolicy = "p";
                }).Should().NotBeNull();
        }

        AssertDownloadStatusCode(DownloadError.NotFound, StatusCodes.Status404NotFound);
        AssertDownloadStatusCode(DownloadError.PreconditionFailed, StatusCodes.Status412PreconditionFailed);
        AssertDownloadStatusCode(DownloadError.RangeNotSatisfiable, StatusCodes.Status416RangeNotSatisfiable);
        AssertDownloadStatusCode(DownloadError.UnsupportedRange, StatusCodes.Status501NotImplemented);
        AssertDownloadStatusCode(DownloadError.Unavailable, StatusCodes.Status503ServiceUnavailable);
        AssertDownloadStatusCode(DownloadError.InvalidRequest, StatusCodes.Status400BadRequest);
    }

    [Fact]
    public async Task ReceivingStreamCoversSyncAsyncReadsAndUnsupportedMembersAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var sink = new MinimalProgressSink();
        var data = Encoding.UTF8.GetBytes("0123456789");
        await using var inner = new MemoryStream(data);
        await using var stream = new ReceivingStream(inner, data.Length, sink);

        stream.CanRead.Should().BeTrue();
        stream.CanSeek.Should().BeFalse();
        stream.CanWrite.Should().BeFalse();

        Action getLength = () => _ = stream.Length;
        getLength.Should().ThrowExactly<NotSupportedException>();
        Action getPos = () => _ = stream.Position;
        getPos.Should().ThrowExactly<NotSupportedException>();
        Action setPos = () => stream.Position = 0;
        setPos.Should().ThrowExactly<NotSupportedException>();
        Action flush = () => stream.Flush();
        flush.Should().ThrowExactly<NotSupportedException>();
        Action seek = () => stream.Seek(0, SeekOrigin.Begin);
        seek.Should().ThrowExactly<NotSupportedException>();
        Action setLength = () => stream.SetLength(0);
        setLength.Should().ThrowExactly<NotSupportedException>();
        Action write = () => stream.Write(new byte[1], 0, 1);
        write.Should().ThrowExactly<NotSupportedException>();

        ReadSyncChunk(stream, "0123");

        var asyncBuf = new byte[6];
        var readAsync = await stream.ReadAsync(asyncBuf.AsMemory(), ct);
        readAsync.Should().Be(6);
        Encoding.UTF8.GetString(asyncBuf).Should().Be("456789");
    }

    private static void ReadSyncChunk(
        Stream stream,
        string expected)
    {
        var syncBuf = new byte[expected.Length];
        stream.Read(syncBuf, 0, syncBuf.Length).Should().Be(expected.Length);
        Encoding.UTF8.GetString(syncBuf).Should().Be(expected);
    }

    [Fact]
    public async Task HttpDownloadExecutorAndHeaderHelperCoverEdgeCasesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var downloadMock = new Mock<IDownloadStorage>(MockBehavior.Strict);
        DownloadRequest? lastRequest = null;
        string? versionToReturn = null;
        string? contentTypeToReturn = null;
        var supportsRange = true;

        downloadMock
            .Setup(s => s.OpenReadAsync(It.IsAny<DownloadRequest>(), It.IsAny<CancellationToken>()))
            .Returns((
                DownloadRequest req,
                CancellationToken _) =>
            {
                lastRequest = req;
                return Task.FromResult(
                    new DownloadResult(
                        new MemoryStream(Encoding.UTF8.GetBytes("hello")),
                        length: 5,
                        contentType: contentTypeToReturn,
                        version: versionToReturn,
                        lastModified: null,
                        contentRange: null,
                        supportsRange: supportsRange));
            });

        var services = new ServiceCollection();
        services.AddUploadEndpoints();
        services.AddKeyedSingleton<IDownloadStorage>("dl", (_, _) => downloadMock.Object);
        using var sp = services.BuildServiceProvider(validateScopes: true);
        var executor = sp.GetRequiredService<IHttpDownloadExecutor>();

        // 1. Missing download target throws InvalidOperationException.
        var missingCtx = new DefaultHttpContext { RequestServices = sp };
        Func<Task> missingTarget = () => executor.ExecuteAsync(
            missingCtx,
            new DownloadExecutionOptions { TargetName = "nope", Id = "1" },
            cancellationToken: ct);
        await missingTarget.Should().ThrowExactlyAsync<InvalidOperationException>()
            .WithMessage("*nope*");

        // 2. Non-bytes / multi-range header, CRLF If-Match, null Version, CRLF ContentType, linked tokens.
        versionToReturn = null;
        contentTypeToReturn = "text/plain\r\nX-Injected: 1";
        supportsRange = false;
        using var reqAbortedCts = new CancellationTokenSource();
        var ctx1 = new DefaultHttpContext
        {
            RequestServices = sp,
            RequestAborted = reqAbortedCts.Token,
        };
        ctx1.Request.Method = HttpMethods.Get;
        ctx1.Request.Headers[HeaderNames.Range] = "items=0-2";
        ctx1.Request.Headers[HeaderNames.IfMatch] = "bad\r\ntag";
        ctx1.Response.Body = new MemoryStream();

        await executor.ExecuteAsync(
            ctx1,
            new DownloadExecutionOptions
            {
                TargetName = "dl",
                Id = "file-1",
                FileName = "dir/sub/report\u0001\"name.txt",
                Inline = true,
                EnableRangeProcessing = true,
            },
            cancellationToken: ct);

        lastRequest.Should().NotBeNull();
        lastRequest.Range.Should().BeNull();
        lastRequest.IfMatch.Should().BeNull();
        ctx1.Response.ContentType.Should().Be("application/octet-stream");
        ctx1.Response.Headers.AcceptRanges.ToString().Should().Be("none");
        ctx1.Response.Headers.ContentDisposition.ToString().Should().StartWith("inline;");

        // 3. Suffix byte range (bytes=-2), unquoted version, invalid content type, non-cancelable caller token.
        versionToReturn = "v1";
        contentTypeToReturn = "not-a-valid-media-type";
        supportsRange = true;
        var ctx2 = new DefaultHttpContext { RequestServices = sp };
        ctx2.Request.Method = HttpMethods.Get;
        ctx2.Request.Headers[HeaderNames.Range] = "bytes=-2";
        ctx2.Response.Body = new MemoryStream();

        await executor.ExecuteAsync(
            ctx2,
            new DownloadExecutionOptions { TargetName = "dl", Id = "file-2" },
            cancellationToken: CancellationToken.None);

        lastRequest.Range.Should().BeNull();
        ctx2.Response.Headers.ETag.ToString().Should().Be("\"v1\"");
        ctx2.Response.ContentType.Should().Be("application/octet-stream");

        // 4. Valid byte range with If-Range ETag, CRLF version -> omitted ETag, valid ContentType.
        versionToReturn = "bad\nver";
        contentTypeToReturn = "application/pdf";
        var ctx3 = new DefaultHttpContext { RequestServices = sp };
        ctx3.Request.Method = HttpMethods.Get;
        ctx3.Request.Headers[HeaderNames.Range] = "bytes=0-3";
        ctx3.Request.Headers[HeaderNames.IfRange] = "\"etag-1\"";
        ctx3.Response.Body = new MemoryStream();

        await executor.ExecuteAsync(
            ctx3,
            new DownloadExecutionOptions { TargetName = "dl", Id = "file-3" },
            cancellationToken: ct);

        lastRequest.Range.Should().Be(new DownloadRange(0, 3));
        lastRequest.IfMatch.Should().Be("\"etag-1\"");
        ctx3.Response.Headers.ETag.Should().BeEmpty();
        ctx3.Response.ContentType.Should().Be("application/pdf");

        // 5. Unmatched quote-only version -> null ETag (FormatEntityTag sanitized empty branch).
        versionToReturn = "\"";
        var ctx4 = new DefaultHttpContext { RequestServices = sp };
        ctx4.Request.Method = HttpMethods.Get;
        ctx4.Response.Body = new MemoryStream();

        await executor.ExecuteAsync(
            ctx4,
            new DownloadExecutionOptions { TargetName = "dl", Id = "file-4" },
            cancellationToken: ct);
        ctx4.Response.Headers.ETag.Should().BeEmpty();
    }

    [Fact]
    public async Task UploadRequestProgressForwardsScannerAndStorageUpdatesAndIgnoresNonCapableSinkAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var fullSink = new FullProgressSink();
        var fullProgress = new UploadRequestProgress(fullSink, contentLength: 100);

        await fullProgress.ReportAsync(new UploadProgress(UploadStage.Receiving), ct);
        await fullProgress.ReportFileAsync(new UploadFileProgress(1, UploadStage.Storing, UploadFileStageStatus.Completed), ct);
        await fullProgress.ReportMimeDetectorAsync(new UploadMimeDetectorProgress(1, "d1", UploadMimeDetectorStatus.Completed), ct);
        await fullProgress.ReportScannerAsync(new UploadScannerProgress(1, "s1", UploadScannerStatus.Completed, ScanVerdict.Clean), ct);
        await fullProgress.ReportStorageTargetAsync(new UploadStorageTargetProgress(1, "t1", UploadStorageTargetStatus.Completed), ct);

        fullSink.Scanners.Should().ContainSingle();
        fullSink.StorageTargets.Should().ContainSingle();

        var minimalSink = new MinimalProgressSink();
        var minimalProgress = new UploadRequestProgress(minimalSink, contentLength: null);
        await minimalProgress.ReportFileAsync(new UploadFileProgress(1, UploadStage.Storing, UploadFileStageStatus.Completed), ct);
        await minimalProgress.ReportMimeDetectorAsync(new UploadMimeDetectorProgress(1, "d1", UploadMimeDetectorStatus.Completed), ct);
        await minimalProgress.ReportScannerAsync(new UploadScannerProgress(1, "s1", UploadScannerStatus.Completed, ScanVerdict.Clean), ct);
        await minimalProgress.ReportStorageTargetAsync(new UploadStorageTargetProgress(1, "t1", UploadStorageTargetStatus.Completed), ct);
        minimalSink.Progresses.Should().BeEmpty();
    }

    [Fact]
    public void BuilderExtensionsExecutionScopeBufferedSourceAndHttpUploadExecutorCoverEdgeCases()
    {
        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddSource("s1", _ => new NoOpHttpUploadSource())
            .ReplaceSource("s1", _ => new NoOpHttpUploadSource()));

        Action badFactoryLifetime = () => services.AddFileTransfer(ft =>
            ft.AddSource("bad1", _ => new NoOpHttpUploadSource(), (ServiceLifetime)999));
        badFactoryLifetime.Should().ThrowExactly<ArgumentOutOfRangeException>();

        Action badTypeLifetime = () => services.AddFileTransfer(ft =>
            ft.AddSource<NoOpHttpUploadSource>("bad2", (ServiceLifetime)999));
        badTypeLifetime.Should().ThrowExactly<ArgumentOutOfRangeException>();

        Action nullScopeFactory = () => _ = new DefaultUploadExecutionScopeFactory(null!);
        nullScopeFactory.Should().ThrowExactly<ArgumentNullException>();

        var presignedMock = new Mock<IPresignedUploadStorage>(MockBehavior.Strict);
        var capProviderMock = new Mock<IUploadStorage>(MockBehavior.Strict);
        var capInterface = capProviderMock.As<IStorageCapabilityProvider>();
        IPresignedUploadStorage? outCap = presignedMock.Object;
        capInterface.Setup(p => p.TryGetCapability(out outCap)).Returns(true);

        var scopeServices = new ServiceCollection();
        scopeServices.AddKeyedSingleton<IUploadStorage>("q", (_, _) => capProviderMock.Object);
        using var scopeProvider = scopeServices.BuildServiceProvider(validateScopes: true);
        var scopeFactory = new DefaultUploadExecutionScopeFactory(scopeProvider.GetRequiredService<IServiceScopeFactory>());
        using var execScope = scopeFactory.CreateScope();
        execScope.GetPresignedStorageOrDefault("q").Should().BeSameAs(presignedMock.Object);

        var buffered = new BufferedFormUploadSource();
        var ctxWithoutFeature = new DefaultHttpContext();
        Action missingFeature = () => buffered.ConfigureRequest(ctxWithoutFeature, new UploadLimits());
        missingFeature.Should().ThrowExactly<InvalidOperationException>();

        var ctxReadOnly = new DefaultHttpContext();
        ctxReadOnly.Features.Set<IHttpMaxRequestBodySizeFeature>(new ReadOnlyMaxRequestBodySizeFeature());
        Action readOnlyFeature = () => buffered.ConfigureRequest(ctxReadOnly, new UploadLimits());
        readOnlyFeature.Should().ThrowExactly<InvalidOperationException>();
    }

    [Fact]
    public async Task HttpUploadExecutorTryCreateProgressFallbackBranchesAsync()
    {
        var ct = TestContext.Current.CancellationToken;

        // Branch 1: no IUploadProgressNotifier registered.
        var noNotifierServices = new ServiceCollection();
        noNotifierServices.AddFileTransfer(ft => ConfigureMinimalPipeline(ft
            .AddSource<NoOpHttpUploadSource>("noop")
            .AddTarget("t", _ => CreateUploadStorageMock())));
        noNotifierServices.AddUploadEndpoints();
        // Remove IUploadProgressNotifier to exercise the null-notifier branch.
        for (var i = noNotifierServices.Count - 1; i >= 0; i--)
        {
            if (noNotifierServices[i].ServiceType == typeof(IUploadProgressNotifier))
            {
                noNotifierServices.RemoveAt(i);
            }
        }

        using (var sp = noNotifierServices.BuildServiceProvider(validateScopes: true))
        {
            var exec = sp.GetRequiredService<IHttpUploadExecutor>();
            var ctx = new DefaultHttpContext { RequestServices = sp };
            var res = await exec.ExecuteAsync(
                ctx,
                new UploadExecutionOptions { SourceName = "noop", TargetName = "t" },
                progress: null,
                cancellationToken: ct);
            res.Files.Should().ContainSingle();
        }

        // Branch 2 & 3: notifier registered, missing user claim, then missing X-Upload-Id header.
        var withNotifier = new ServiceCollection();
        withNotifier.AddFileTransfer(ft => ConfigureMinimalPipeline(ft
            .AddAspNetCoreEndpoints()
            .AddSource<NoOpHttpUploadSource>("noop")
            .AddTarget("t", _ => CreateUploadStorageMock())));
        using (var sp = withNotifier.BuildServiceProvider(validateScopes: true))
        {
            var exec = sp.GetRequiredService<IHttpUploadExecutor>();

            var noUserCtx = new DefaultHttpContext { RequestServices = sp };
            (await exec.ExecuteAsync(
                noUserCtx,
                new UploadExecutionOptions { SourceName = "noop", TargetName = "t" },
                progress: null,
                cancellationToken: ct)).Files.Should().ContainSingle();

            var noHeaderCtx = CreateAuthenticatedContext(sp, "alice");
            (await exec.ExecuteAsync(
                noHeaderCtx,
                new UploadExecutionOptions { SourceName = "noop", TargetName = "t" },
                progress: null,
                cancellationToken: ct)).Files.Should().ContainSingle();
        }
    }

    [Fact]
    public async Task ConstructorNullGuardsAndWorkerProcessDelegationAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var scopeFactory = new Mock<IUploadExecutionScopeFactory>(MockBehavior.Strict).Object;
        var jobStore = new InMemoryUploadJobStore();
        var promo = new Mock<IUploadPromotionService>(MockBehavior.Strict).Object;
        var cancelReg = new Mock<IUploadJobCancellationRegistry>(MockBehavior.Strict).Object;
        var selector = new DefaultUploadJobDispatcherSelector([]);
        var processorMock = new Mock<IUploadJobProcessor>(MockBehavior.Strict);
        processorMock.Setup(p => p.ProcessJobAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var queue = new Mock<IAsyncUploadQueue>(MockBehavior.Strict).Object;

        // DefaultUploadJobProcessor null guards + default optional args
        Action p1 = () => _ = new DefaultUploadJobProcessor(null!, jobStore, promo, cancelReg);
        Action p2 = () => _ = new DefaultUploadJobProcessor(scopeFactory, null!, promo, cancelReg);
        Action p3 = () => _ = new DefaultUploadJobProcessor(scopeFactory, jobStore, null!, cancelReg);
        Action p4 = () => _ = new DefaultUploadJobProcessor(scopeFactory, jobStore, promo, null!);
        p1.Should().ThrowExactly<ArgumentNullException>();
        p2.Should().ThrowExactly<ArgumentNullException>();
        p3.Should().ThrowExactly<ArgumentNullException>();
        p4.Should().ThrowExactly<ArgumentNullException>();
        _ = new DefaultUploadJobProcessor(scopeFactory, jobStore, promo, cancelReg);

        // DefaultAsyncUploadExecutor null guards + default optional args
        Action a1 = () => _ = new DefaultAsyncUploadExecutor(null!, jobStore, selector, cancelReg);
        Action a2 = () => _ = new DefaultAsyncUploadExecutor(scopeFactory, null!, selector, cancelReg);
        Action a3 = () => _ = new DefaultAsyncUploadExecutor(scopeFactory, jobStore, null!, cancelReg);
        Action a4 = () => _ = new DefaultAsyncUploadExecutor(scopeFactory, jobStore, selector, null!);
        a1.Should().ThrowExactly<ArgumentNullException>();
        a2.Should().ThrowExactly<ArgumentNullException>();
        a3.Should().ThrowExactly<ArgumentNullException>();
        a4.Should().ThrowExactly<ArgumentNullException>();
        _ = new DefaultAsyncUploadExecutor(scopeFactory, jobStore, selector, cancelReg);

        // QuarantineReaperHostedService null guards + default optional args
        Action r1 = () => _ = new QuarantineReaperHostedService(null!, jobStore);
        Action r2 = () => _ = new QuarantineReaperHostedService(scopeFactory, null!);
        r1.Should().ThrowExactly<ArgumentNullException>();
        r2.Should().ThrowExactly<ArgumentNullException>();
        using var reaper = new QuarantineReaperHostedService(scopeFactory, jobStore);
        reaper.Should().NotBeNull();

        // UploadProcessingWorker null guards + default optional args + ProcessJobAsync delegation
        Action w1 = () => _ = new UploadProcessingWorker(null!, jobStore, queue);
        Action w2 = () => _ = new UploadProcessingWorker(processorMock.Object, null!, queue);
        Action w3 = () => _ = new UploadProcessingWorker(processorMock.Object, jobStore, null!);
        w1.Should().ThrowExactly<ArgumentNullException>();
        w2.Should().ThrowExactly<ArgumentNullException>();
        w3.Should().ThrowExactly<ArgumentNullException>();
        using var worker = new UploadProcessingWorker(processorMock.Object, jobStore, queue);
        var delegatedId = Guid.NewGuid();
        await worker.ProcessJobAsync(delegatedId, ct);
        processorMock.Verify(p => p.ProcessJobAsync(delegatedId, ct), Times.Once);

        // DefaultDirectUploadExecutor null guards + default optional args
        Action d1 = () => _ = new DefaultDirectUploadExecutor(null!, jobStore, selector);
        Action d2 = () => _ = new DefaultDirectUploadExecutor(scopeFactory, null!, selector);
        Action d3 = () => _ = new DefaultDirectUploadExecutor(scopeFactory, jobStore, null!);
        d1.Should().ThrowExactly<ArgumentNullException>();
        d2.Should().ThrowExactly<ArgumentNullException>();
        d3.Should().ThrowExactly<ArgumentNullException>();
        _ = new DefaultDirectUploadExecutor(scopeFactory, jobStore, selector);
    }

    private static void AssertDownloadStatusCode(
        DownloadError error,
        int expectedStatusCode)
    {
        var result = UploadEndpoints.ToResult(new DownloadFailedException(error, "err"));
        ((IStatusCodeHttpResult)result).StatusCode.Should().Be(expectedStatusCode);
    }

    private static DefaultHttpContext CreateAuthenticatedContext(
        IServiceProvider serviceProvider,
        string userId)
    {
        var context = new DefaultHttpContext
        {
            RequestServices = serviceProvider,
            User = new ClaimsPrincipal(
                new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId)], "Test")),
        };
        return context;
    }

    private static UploadJob CreateSampleJob(UploadJobMode mode)
    {
        var now = DateTimeOffset.UtcNow;
        return new UploadJob
        {
            JobId = Guid.NewGuid(),
            OwnerId = "alice",
            Mode = mode,
            Status = UploadJobStatus.PendingScan,
            PipelineName = "default",
            QuarantineTargetName = "q",
            DestinationTargetName = "d",
            Files = [],
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
    }

    private static IUploadStorage CreateUploadStorageMock()
    {
        var storage = new Mock<IUploadStorage>(MockBehavior.Strict);
        storage.Setup(s => s.StoreAsync(
                It.IsAny<ValidatedUpload>(),
                It.IsAny<Stream>(),
                It.IsAny<IProgress<long>>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                ValidatedUpload upload,
                Stream _,
                IProgress<long>? _,
                CancellationToken _) => Task.FromResult(new StorageReceipt(upload.Key)));
        storage.Setup(s => s.StoreAsync(
                It.IsAny<ValidatedUpload>(),
                It.IsAny<Stream>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                ValidatedUpload upload,
                Stream _,
                CancellationToken _) => Task.FromResult(new StorageReceipt(upload.Key)));
        return storage.Object;
    }

    private static IDownloadStorage CreateDownloadStorageMock() =>
        new Mock<IDownloadStorage>(MockBehavior.Strict).Object;

    private void ConfigureMinimalPipeline(IFileTransferBuilder builder)
    {
        var scanMock = new Mock<IUploadScanner>(MockBehavior.Strict);
        scanMock.SetupGet(s => s.MaximumFileBytes).Returns(1024L * 1024L);
        scanMock.Setup(s => s.ScanAsync(It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ScanVerdict.Clean);
        builder
            .AddStaging("shared", new UploadStagingOptions { Directory = Path.Combine(_root, "staging") })
            .AddPipeline(
                "default",
                p => p
                    .UseStaging("shared")
                    .AllowMimeTypes("text/plain")
                    .UseMimeDetector(_ => new FixedMimeDetectorStub("text/plain"))
                    .UseScanner(_ => scanMock.Object));
    }
}
