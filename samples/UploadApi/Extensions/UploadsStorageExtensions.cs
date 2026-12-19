using UploadApi.Options;

namespace UploadApi.Extensions;

internal static class UploadsStorageExtensions
{
    public static UploadsStoragePaths ResolveUploadsStoragePaths(
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var settings = new UploadsStorageSettings();
        configuration.GetSection(UploadsStorageSettings.SectionName).Bind(settings);

        var dataRoot = Path.GetFullPath(
            string.IsNullOrWhiteSpace(settings.DataRoot) ? "sample-data" : settings.DataRoot.Trim(),
            environment.ContentRootPath);

        var stagingDirectory = ResolveDirectory(
            settings.StagingDirectory,
            Path.Combine(dataRoot, "staging"),
            environment.ContentRootPath);

        var configuredQuarantine = !string.IsNullOrWhiteSpace(settings.QuarantineDirectory)
            ? settings.QuarantineDirectory
            : settings.IntermediateDirectory;

        var quarantineDirectory = ResolveDirectory(
            configuredQuarantine,
            Path.Combine(dataRoot, "quarantine"),
            environment.ContentRootPath);

        var finalDirectory = ResolveDirectory(
            settings.FinalDirectory,
            Path.Combine(dataRoot, "final"),
            environment.ContentRootPath);

        return new UploadsStoragePaths(stagingDirectory, quarantineDirectory, finalDirectory);
    }

    private static string ResolveDirectory(
        string? configuredPath,
        string fallbackPath,
        string basePath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return fallbackPath;
        }

        return Path.GetFullPath(configuredPath.Trim(), basePath);
    }
}
