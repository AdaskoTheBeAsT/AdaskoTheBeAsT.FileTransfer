using AdaskoTheBeAsT.FileScan.Client.Http;
using AdaskoTheBeAsT.FileScan.Contracts;
using Microsoft.Extensions.Http.Resilience;

namespace AdaskoTheBeAsT.FileTransfer.Scanner.FileScan;

/// <summary>Configuration for <see cref="FileScanUploadScanner"/>.</summary>
public sealed class FileScanUploadScannerOptions
{
    private string _url = string.Empty;

    /// <summary>
    /// Base HTTP/HTTPS URL of the <c>AdaskoTheBeAsT.FileScan.WebApi</c> service (for example, <c>http://filescan:8080</c>).
    /// Required when constructing <see cref="FileScanUploadScanner"/> without an externally registered <see cref="IFileScanScannerClient"/>.
    /// When omitted in DI registration extensions, <see cref="IFileScanScannerClient"/> is resolved from <see cref="IServiceProvider"/>.
    /// </summary>
    public string Url
    {
        get => _url;
        init => _url = value ?? string.Empty;
    }

    /// <summary>Alias for <see cref="Url"/>.</summary>
    public string BaseUrl
    {
        get => _url;
        init => _url = value ?? string.Empty;
    }

    /// <summary>The verified per-file limit of the deployed FileScan WebAPI service, in bytes.</summary>
    public required long MaximumFileBytes { get; init; }

    /// <summary>Deadline for sending the file or reference to FileScan and receiving the verdict.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Connection timeout when establishing a new HTTP connection to the FileScan WebAPI.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Maximum seekable request body size eligible for automatic HTTP retry.</summary>
    public long MaxRetryableContentBytes { get; init; } = 1024 * 1024;

    /// <summary>Optional per-scan engine options forwarded to <see cref="IFileScanScannerClient"/>.</summary>
    public ScanEngineOptions? ScanOptions { get; init; }

    /// <summary>Optional authentication settings for the FileScan WebAPI.</summary>
    public FileScanClientAuthenticationOptions? Authentication { get; init; }

    /// <summary>
    /// Optional FileScan payload store name mounted read-only over <see cref="UploadStaging.RootDirectory"/>.
    /// When configured, <see cref="IStagedUploadScanner.ScanStagedFileAsync"/> invokes <c>ScanReferenceAsync</c>
    /// to avoid re-streaming staged bytes over HTTP.
    /// </summary>
    public string? StagedStoreName { get; init; }

    /// <summary>Optional customization callback for the underlying <see cref="HttpStandardResilienceOptions"/>.</summary>
    public Action<HttpStandardResilienceOptions>? ConfigureResilience { get; init; }
}
