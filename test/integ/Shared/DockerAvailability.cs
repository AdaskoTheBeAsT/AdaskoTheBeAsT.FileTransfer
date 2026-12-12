using System.Diagnostics;

namespace AdaskoTheBeAsT.FileTransfer.IntegrationTests;

/// <summary>Detects whether a Linux-capable Docker daemon is reachable so container tests skip cleanly when unavailable.</summary>
internal static class DockerAvailability
{
    private static readonly Lazy<bool> LinuxContainersAvailable = new(
        ProbeLinuxDocker,
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>True when Linux containers can run locally and <c>FILETRANSFER_SKIP_DOCKER_TESTS</c> is not set to <c>1</c>.</summary>
    public static bool IsLinuxContainersAvailable => LinuxContainersAvailable.Value;

    private static bool ProbeLinuxDocker()
    {
        var skip = Environment.GetEnvironmentVariable("FILETRANSFER_SKIP_DOCKER_TESTS");
        if (string.Equals(skip, "1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(skip, "true", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "docker",
                    Arguments = "info --format \"{{.OSType}}\"",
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

            if (!process.WaitForExit(3000))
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

            if (process.ExitCode != 0)
            {
                return false;
            }

            var osType = process.StandardOutput.ReadToEnd().Trim().Trim('"');
            return string.Equals(osType, "linux", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
