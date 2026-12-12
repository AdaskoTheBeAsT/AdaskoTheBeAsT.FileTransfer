using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AdaskoTheBeAsT.FileScan.Engine.ClamAV;
using AdaskoTheBeAsT.FileScan.Engine.Composite;
using AdaskoTheBeAsT.FileScan.Engine.YaraX.Remote;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes;
using AdaskoTheBeAsT.FileTransfer.IntegrationTests;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Scanner.FileScan.IntegrationTest;

public sealed class YaraXFixture : IAsyncLifetime
{
    public const string DefaultImage = "adaskothebeast/yarax-webapi:chiseled";
    private const int YaraXPort = 8080;

    private static readonly Lazy<bool> ImageAvailableLazy = new(
        ProbeImageAvailable,
        LazyThreadSafetyMode.ExecutionAndPublication);

    private IContainer? _container;

    // Benign synthetic marker rule bundled in AdaskoTheBeAsT.YaraX.WebApi's rules/default.yar.
    public static byte[] SmokeTestMarkerBytes { get; } =
        "Benign document containing ADASKOTHEBEAST-YARAX-TEST-MARKER-7F9A3C for verification.\n"u8.ToArray();

    public static string ImageName =>
        Environment.GetEnvironmentVariable("FILETRANSFER_YARAX_IMAGE") is { Length: > 0 } configured
            ? configured
            : DefaultImage;

    public static bool IsContainerReady =>
        DockerAvailability.IsLinuxContainersAvailable && ImageAvailableLazy.Value;

    public string BaseUrl { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        if (!IsContainerReady)
        {
            return;
        }

        _container = new ContainerBuilder(ImageName)
            .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
            .WithPortBinding(YaraXPort, assignRandomHostPort: true)
            .WithWaitStrategy(
                Wait.ForUnixContainer()
                    .UntilHttpRequestIsSucceeded(request => request.ForPort(YaraXPort).ForPath("/health/ready")))
            .Build();

        await _container.StartAsync();

        var port = _container.GetMappedPublicPort(YaraXPort);
        BaseUrl = $"http://{_container.Hostname}:{port}";
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    private static bool ProbeImageAvailable()
    {
        if (!DockerAvailability.IsLinuxContainersAvailable)
        {
            return false;
        }

        var image = ImageName;
        return RunDockerCheck($"image inspect --format \"{{{{.Id}}}}\" \"{image}\"")
               || RunDockerCheck($"manifest inspect \"{image}\"");
    }

    private static bool RunDockerCheck(string arguments)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "docker",
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };

            if (!process.Start())
            {
                return false;
            }

            var stdoutDrain = process.StandardOutput.ReadToEndAsync();
            var stderrDrain = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(10_000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    /* best-effort */
                }

                return false;
            }

            Task.WaitAll([stdoutDrain, stderrDrain], 1000);
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}

public sealed class FileScanYaraXContainerTests(YaraXFixture fixture) : IClassFixture<YaraXFixture>
{
    public static bool YaraXContainerAvailable => YaraXFixture.IsContainerReady;

    private static readonly byte[] ValidPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [Fact(
        Skip = "Linux Docker or adaskothebeast/yarax-webapi:chiseled image is unavailable.",
        SkipUnless = nameof(YaraXContainerAvailable))]
    [Trait("Category", "Testcontainers")]
    public async Task RealYaraXContainerViaFileScanEngineReturnsCleanForBenignContentAndInfectedForSmokeTestMarker()
    {
        var token = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddFileScanYaraXRemoteHttpEngine(
            yara =>
            {
                yara.Url = fixture.BaseUrl;
                yara.Timeout = TimeSpan.FromSeconds(30);
            },
            engine => engine.MaximumFileBytes = 8 * 1024 * 1024);
        services.AddFileScanEngineUploadScanner(
            "yarax",
            new FileScanEngineUploadScannerOptions { Timeout = TimeSpan.FromSeconds(30) });

        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var scanner = provider.GetRequiredKeyedService<IUploadScanner>("yarax");

        using var clean = new MemoryStream("This is a clean plain-text document.\n"u8.ToArray());
        (await scanner.ScanAsync(clean, clean.Length, token)).Should().Be(ScanVerdict.Clean);

        using var matched = new MemoryStream(YaraXFixture.SmokeTestMarkerBytes);
        (await scanner.ScanAsync(matched, matched.Length, token)).Should().Be(ScanVerdict.Infected);
    }

    [Fact(
        Skip = "Linux Docker or adaskothebeast/yarax-webapi:chiseled image is unavailable.",
        SkipUnless = nameof(YaraXContainerAvailable))]
    [Trait("Category", "Testcontainers")]
    public async Task
        UploadPipelineWithParallelDetectorsAndFileScanYaraXRemoteEngineValidatesThreeFieldsAndBlocksMatch()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"filescan-yarax-integ-{Guid.NewGuid():N}");
        var stagingDir = Path.Combine(root, "staging");
        var storageDir = Path.Combine(root, "storage");
        try
        {
            var services = new ServiceCollection();
            services.AddFileScanYaraXRemoteHttpEngine(
                yara =>
                {
                    yara.Url = fixture.BaseUrl;
                    yara.Timeout = TimeSpan.FromSeconds(30);
                },
                engine => engine.MaximumFileBytes = 8 * 1024 * 1024);
            services.AddFileTransfer(ft => ft
                .AddPipeline(
                    "docs",
                    p => p
                        .UseStaging(new UploadStagingOptions { Directory = stagingDir })
                        .AllowMimeTypes("image/png", "text/plain")
                        .RequireMimeExtensionMatch()
                        .AddLibmagicMimeDetector()
                        .AddManagedCodeMimeTypesMimeDetector()
                        .UseParallelMimeDetectors()
                        .UseMimeDetectionStrategy(UploadMimeDetectionStrategy.Consensus)
                        .UseFileScanEngine(
                            new FileScanEngineUploadScannerOptions { Timeout = TimeSpan.FromSeconds(30) }))
                .AddDirectoryTarget("disk", storageDir));

            await using var provider = services.BuildServiceProvider(validateScopes: true);
            var pipeline = provider.GetRequiredKeyedService<UploadPipeline>("docs");
            var storage = provider.GetRequiredKeyedService<IUploadStorage>("disk");

            // 1. Clean PNG with matching .png extension succeeds and reports all 3 MIME fields.
            var ok = await pipeline.RunAsync(
                async (
                    workspace,
                    ct) =>
                {
                    var (_, stream) = workspace.CreateFile(new("files", "clean.png"));
                    await using (stream)
                    {
                        await stream.WriteAsync(ValidPng, ct);
                    }

                    return [];
                },
                storage,
                UploadLimits.Buffered,
                cancellationToken: token);

            var validated = ok.Files.Should().ContainSingle().Which;
            validated.File.MimeType.Should().Be("image/png");
            validated.File.Extension.Should().Be(".png");
            validated.File.ExtensionMatchesMimeType.Should().BeTrue();
            File.Exists(Path.Combine(storageDir, validated.Storage.Id)).Should().BeTrue();

            // 2. Spoofed extension (.jpg with PNG bytes) is rejected when RequireMimeExtensionMatch is enabled.
            Func<Task> mismatchAct = () => pipeline.RunAsync(
                async (
                    workspace,
                    ct) =>
                {
                    var (_, stream) = workspace.CreateFile(new("files", "spoofed.jpg"));
                    await using (stream)
                    {
                        await stream.WriteAsync(ValidPng, ct);
                    }

                    return [];
                },
                storage,
                UploadLimits.Buffered,
                cancellationToken: token);

            (await mismatchAct.Should().ThrowExactlyAsync<UploadRejectedException>())
                .Which.Error.Should().Be(UploadError.MimeNotAllowed);

            // 3. File matching YARA-X smoke test rule is rejected as Malware and not persisted.
            Func<Task> infectedAct = () => pipeline.RunAsync(
                async (
                    workspace,
                    ct) =>
                {
                    var (_, stream) = workspace.CreateFile(new("files", "marker.txt"));
                    await using (stream)
                    {
                        await stream.WriteAsync(YaraXFixture.SmokeTestMarkerBytes, ct);
                    }

                    return [];
                },
                storage,
                UploadLimits.Buffered,
                cancellationToken: token);

            (await infectedAct.Should().ThrowExactlyAsync<UploadRejectedException>())
                .Which.Error.Should().Be(UploadError.Malware);

            Directory.GetFiles(storageDir).Should().ContainSingle();
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact(
        Skip = "Linux Docker or adaskothebeast/yarax-webapi:chiseled image is unavailable.",
        SkipUnless = nameof(YaraXContainerAvailable))]
    [Trait("Category", "Testcontainers")]
    public async Task CompositeFileScanEngineWithClamAvAndRealYaraXRequiresBothCleanToCommit()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"filescan-composite-{Guid.NewGuid():N}");
        var stagingDir = Path.Combine(root, "staging");
        var storageDir = Path.Combine(root, "storage");

        using var listener = TcpListener.Create(0);
        listener.Start();
        var clamdPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        var nextClamdReply = "stream: OK\0";

        using var serverCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var serverTask = Task.Run(
            async () =>
            {
                while (!serverCts.IsCancellationRequested)
                {
                    try
                    {
                        using var client = await listener.AcceptTcpClientAsync(serverCts.Token);
                        using var stream = client.GetStream();
                        var command = new byte[10];
                        await stream.ReadExactlyAsync(command, serverCts.Token);
                        var frame = new byte[4];
                        var buffer = new byte[128 * 1024];
                        while (true)
                        {
                            await stream.ReadExactlyAsync(frame, serverCts.Token);
                            var size = BinaryPrimitives.ReadInt32BigEndian(frame);
                            if (size == 0)
                            {
                                break;
                            }

                            await stream.ReadExactlyAsync(buffer.AsMemory(0, size), serverCts.Token);
                        }

                        await stream.WriteAsync(Encoding.ASCII.GetBytes(nextClamdReply), serverCts.Token);
                        client.Client.Shutdown(SocketShutdown.Send);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch
                    {
                        // Short-circuited connection when sibling YARA-X scanner rejects first.
                    }
                }
            },
            CancellationToken.None);

        try
        {
            var services = new ServiceCollection();
            services.AddFileScanClamAvEngine(clam =>
            {
                clam.Host = "127.0.0.1";
                clam.Port = clamdPort;
                clam.MaximumFileBytes = 8 * 1024 * 1024;
            });
            services.AddFileScanYaraXRemoteHttpEngine(
                yara =>
                {
                    yara.Url = fixture.BaseUrl;
                    yara.Timeout = TimeSpan.FromSeconds(30);
                },
                engine => engine.MaximumFileBytes = 8 * 1024 * 1024);
            services.AddFileScanCompositeEngine();

            services.AddFileTransfer(ft => ft
                .AddPipeline(
                    "dual",
                    p => p
                        .UseStaging(new UploadStagingOptions { Directory = stagingDir })
                        .AllowMimeTypes("text/plain")
                        .UseLibmagicMimeDetector()
                        .UseFileScanEngine(
                            new FileScanEngineUploadScannerOptions { Timeout = TimeSpan.FromSeconds(30) }))
                .AddDirectoryTarget("disk", storageDir));

            await using var provider = services.BuildServiceProvider(validateScopes: true);
            var pipeline = provider.GetRequiredKeyedService<UploadPipeline>("dual");
            var storage = provider.GetRequiredKeyedService<IUploadStorage>("disk");

            // 1. Both clean -> committed.
            var ok = await pipeline.RunAsync(
                async (
                    workspace,
                    ct) =>
                {
                    var (_, stream) = workspace.CreateFile(new("files", "clean.txt"));
                    await using (stream)
                    {
                        await stream.WriteAsync("Completely clean document.\n"u8.ToArray(), ct);
                    }

                    return [];
                },
                storage,
                UploadLimits.Buffered,
                cancellationToken: token);

            ok.Files.Should().ContainSingle();

            // 2. ClamAV clean + YARA-X match -> rejected as Malware.
            Func<Task> yaraMatch = () => pipeline.RunAsync(
                async (
                    workspace,
                    ct) =>
                {
                    var (_, stream) = workspace.CreateFile(new("files", "yara.txt"));
                    await using (stream)
                    {
                        await stream.WriteAsync(YaraXFixture.SmokeTestMarkerBytes, ct);
                    }

                    return [];
                },
                storage,
                UploadLimits.Buffered,
                cancellationToken: token);

            (await yaraMatch.Should().ThrowExactlyAsync<UploadRejectedException>())
                .Which.Error.Should().Be(UploadError.Malware);

            // 3. ClamAV FOUND + YARA-X clean -> rejected as Malware.
            nextClamdReply = "stream: Fake.Test.Virus FOUND\0";
            Func<Task> clamdMatch = () => pipeline.RunAsync(
                async (
                    workspace,
                    ct) =>
                {
                    var (_, stream) = workspace.CreateFile(new("files", "clam.txt"));
                    await using (stream)
                    {
                        await stream.WriteAsync("Clean for YaraX but flagged by clamd.\n"u8.ToArray(), ct);
                    }

                    return [];
                },
                storage,
                UploadLimits.Buffered,
                cancellationToken: token);

            (await clamdMatch.Should().ThrowExactlyAsync<UploadRejectedException>())
                .Which.Error.Should().Be(UploadError.Malware);

            Directory.GetFiles(storageDir).Should().ContainSingle();
        }
        finally
        {
            await serverCts.CancelAsync();
            listener.Stop();
            await serverTask;
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
