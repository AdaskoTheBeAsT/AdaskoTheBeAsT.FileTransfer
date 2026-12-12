using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using AdaskoTheBeAsT.FileScan.Engine.ClamAV;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.FileTransfer.Detector.Libmagic;
using AdaskoTheBeAsT.FileTransfer.IntegrationTests;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Scanner.FileScan.IntegrationTest;

public sealed class ClamAvFixture : IAsyncLifetime
{
    private const int ClamdPort = 3310;
    private IContainer? _container;

    // Benign synthetic marker registered as a custom ClamAV .hdb signature inside the container so
    // end-to-end staging tests verify real clamd malware rejection without triggering host AV on EICAR.
    public static byte[] CustomTestSignatureBytes { get; } =
        "ADASKO-FILETRANSFER-CLAMAV-INTEGRATION-MARKER\n"u8.ToArray();

    public string Host { get; private set; } = string.Empty;

    public int Port { get; private set; }

    public async ValueTask InitializeAsync()
    {
        if (!DockerAvailability.IsLinuxContainersAvailable)
        {
            return;
        }

        var md5 = Convert.ToHexStringLower(MD5.HashData(CustomTestSignatureBytes));
        var hdbEntry = Encoding.ASCII.GetBytes(
            $"{md5}:{CustomTestSignatureBytes.Length}:Test.AdaskoFileTransfer.Marker\n");

        _container = new ContainerBuilder("clamav/clamav:1.4")
            .WithPortBinding(ClamdPort, assignRandomHostPort: true)
            .WithResourceMapping(
                hdbEntry,
                FilePath.Of("/var/lib/clamav/test-marker.hdb"),
                0,
                0,
                UnixFileModes.UserRead | UnixFileModes.UserWrite | UnixFileModes.GroupRead | UnixFileModes.OtherRead)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(ClamdPort))
            .Build();

        await _container.StartAsync();

        Host = _container.Hostname;
        Port = _container.GetMappedPublicPort(ClamdPort);
        await WaitForClamdPongAsync(Host, Port, TimeSpan.FromMinutes(3));
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    private static async Task WaitForClamdPongAsync(
        string host,
        int port,
        TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(timeout);
        while (!deadline.IsCancellationRequested)
        {
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(host, port, deadline.Token);
                using var stream = tcp.GetStream();
                await stream.WriteAsync("zPING\0"u8.ToArray(), deadline.Token);
                var buffer = new byte[16];
                var read = await stream.ReadAsync(buffer, deadline.Token);
                if (read >= 5 && Encoding.ASCII.GetString(buffer, 0, read)
                        .StartsWith("PONG\0", StringComparison.Ordinal))
                {
                    return;
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // clamd is still loading virus definitions.
            }

            await Task.Delay(TimeSpan.FromSeconds(1), deadline.Token);
        }

        throw new TimeoutException($"clamd at {host}:{port} did not answer PONG within {timeout}.");
    }
}

public sealed class FileScanClamAvContainerTests(ClamAvFixture fixture) : IClassFixture<ClamAvFixture>
{
    public static bool DockerAvailable => DockerAvailability.IsLinuxContainersAvailable;

    private static readonly byte[] ValidPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    // Standard harmless EICAR test string assembled in memory (never written to host disk).
    private static readonly byte[] EicarBytes = Encoding.ASCII.GetBytes(
        "X5O!P%@AP[4\\PZX54(P^)7CC)7}$EICAR-" + "STANDARD-ANTIVIRUS-TEST-FILE!$H+H*");

    [Fact(Skip = "Linux Docker containers are unavailable.", SkipUnless = nameof(DockerAvailable))]
    [Trait("Category", "Testcontainers")]
    public async Task RealClamdContainerViaFileScanEngineReturnsCleanForBenignContentAndInfectedForEicar()
    {
        var token = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddFileScanClamAvEngine(clam =>
        {
            clam.Host = fixture.Host;
            clam.Port = fixture.Port;
            clam.MaximumFileBytes = 8 * 1024 * 1024;
            clam.ScanTimeout = TimeSpan.FromSeconds(30);
        });
        services.AddFileScanEngineUploadScanner(
            "clamav",
            new FileScanEngineUploadScannerOptions { Timeout = TimeSpan.FromSeconds(30) });

        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var scanner = provider.GetRequiredKeyedService<IUploadScanner>("clamav");

        using var clean = new MemoryStream("This is a clean plain-text document.\n"u8.ToArray());
        (await scanner.ScanAsync(clean, clean.Length, token)).Should().Be(ScanVerdict.Clean);

        using var infected = new MemoryStream(EicarBytes);
        (await scanner.ScanAsync(infected, infected.Length, token)).Should().Be(ScanVerdict.Infected);
    }

    [Fact(Skip = "Linux Docker containers are unavailable.", SkipUnless = nameof(DockerAvailable))]
    [Trait("Category", "Testcontainers")]
    public async Task UploadPipelineWithLibmagicAndFileScanClamAvEngineCommitsCleanPngAndBlocksDetectedSignature()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"filescan-clamav-integ-{Guid.NewGuid():N}");
        var stagingDir = Path.Combine(root, "staging");
        var storageDir = Path.Combine(root, "storage");
        Directory.CreateDirectory(stagingDir);
        Directory.CreateDirectory(storageDir);
        try
        {
            var services = new ServiceCollection();
            services.AddFileScanClamAvEngine(clam =>
            {
                clam.Host = fixture.Host;
                clam.Port = fixture.Port;
                clam.MaximumFileBytes = 8 * 1024 * 1024;
                clam.ScanTimeout = TimeSpan.FromSeconds(30);
            });
            services.AddFileTransfer(ft => ft
                .AddPipeline(
                    "docs",
                    p => p
                        .UseStaging(
                            new UploadStagingOptions
                            {
                                Directory = stagingDir,
                                ByteBudget = 128 * 1024 * 1024,
                                MaxConcurrent = 4,
                            })
                        .AllowMimeTypes("image/png", "text/plain")
                        .UseLibmagicMimeDetector()
                        .UseFileScanEngine(
                            new FileScanEngineUploadScannerOptions { Timeout = TimeSpan.FromSeconds(30) }))
                .AddDirectoryTarget("disk", storageDir));

            await using var provider = services.BuildServiceProvider(validateScopes: true);
            var pipeline = provider.GetRequiredKeyedService<UploadPipeline>("docs");
            var storage = provider.GetRequiredKeyedService<IUploadStorage>("disk");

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

            ok.Files.Should().ContainSingle();
            File.Exists(Path.Combine(storageDir, ok.Files[0].Storage.Id)).Should().BeTrue();

            Func<Task> infectedAct = () => pipeline.RunAsync(
                async (
                    workspace,
                    ct) =>
                {
                    var (_, stream) = workspace.CreateFile(new("files", "marker.txt"));
                    await using (stream)
                    {
                        await stream.WriteAsync(ClamAvFixture.CustomTestSignatureBytes, ct);
                    }

                    return [];
                },
                storage,
                UploadLimits.Buffered,
                cancellationToken: token);

            var blocked = await infectedAct.Should().ThrowAsync<UploadRejectedException>();
            blocked.Which.Error.Should().Be(UploadError.Malware);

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
}
