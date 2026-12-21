using System.Diagnostics;
using AdaskoTheBeAsT.FileScan.Client.Http;
using AdaskoTheBeAsT.FileScan.Contracts;
using Microsoft.Extensions.DependencyInjection;
using TransferScanVerdict = AdaskoTheBeAsT.FileTransfer.ScanVerdict;

namespace AdaskoTheBeAsT.FileTransfer.Scanner.FileScan;

/// <summary>
/// Scans staged upload streams or cloud storage references via the unified Layer 2
/// <see cref="IFileScanScannerClient"/> (<c>AdaskoTheBeAsT.FileScan.Client.Http</c>).
/// </summary>
public sealed class FileScanUploadScanner
    : IStagedUploadScanner, IProgressReportingUploadScanner, INamedUploadScanner, IDisposable
{
    private const string DefaultScannerName = "FileScan.Http";
    private readonly IFileScanScannerClient _client;
    private readonly ServiceProvider? _ownedServiceProvider;
    private readonly TimeSpan _timeout;
    private readonly ScanEngineOptions? _scanOptions;
    private readonly string? _stagedStoreName;
    private int _disposed;

    /// <summary>
    /// Creates a self-contained <see cref="FileScanUploadScanner"/> backed by its own resilient
    /// <see cref="IFileScanScannerClient"/> configured from <paramref name="options"/>.
    /// </summary>
    public FileScanUploadScanner(FileScanUploadScannerOptions options)
    {
        ValidateOptions(options, requireUrl: true);

        _timeout = options.Timeout;
        _scanOptions = FileScanVerdictMapper.CloneScanOptions(options.ScanOptions);
        _stagedStoreName = string.IsNullOrWhiteSpace(options.StagedStoreName) ? null : options.StagedStoreName.Trim();
        MaximumFileBytes = options.MaximumFileBytes;

        var services = new ServiceCollection();
        var optionsCopy = CloneOptions(options);
        services.AddFileScanHttpClient(
            clientOptions => ApplyClientOptions(clientOptions, optionsCopy),
            optionsCopy.ConfigureResilience);

        _ownedServiceProvider = services.BuildServiceProvider();
        try
        {
            _client = _ownedServiceProvider.GetRequiredService<IFileScanScannerClient>();
        }
        catch
        {
            _ownedServiceProvider.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates a <see cref="FileScanUploadScanner"/> wrapping an externally owned <see cref="IFileScanScannerClient"/>
    /// (for example, registered via <c>AddFileScanHttpClient</c> or mocked in tests).
    /// </summary>
    public FileScanUploadScanner(
        IFileScanScannerClient client,
        FileScanUploadScannerOptions options)
    {
        ArgumentNullException.ThrowIfNull(client);
        ValidateOptions(options, requireUrl: false);

        _client = client;
        _timeout = options.Timeout;
        _scanOptions = FileScanVerdictMapper.CloneScanOptions(options.ScanOptions);
        _stagedStoreName = string.IsNullOrWhiteSpace(options.StagedStoreName) ? null : options.StagedStoreName.Trim();
        MaximumFileBytes = options.MaximumFileBytes;
    }

    /// <inheritdoc />
    public string ScannerName => DefaultScannerName;

    /// <inheritdoc />
    public long MaximumFileBytes { get; }

    /// <inheritdoc />
    public async Task<TransferScanVerdict> ScanAsync(
        Stream source,
        long length,
        CancellationToken cancellationToken) =>
        (await ScanDetailedAsync(source, length, cancellationToken).ConfigureAwait(false)).Verdict;

    /// <inheritdoc />
    public Task<UploadScanResult> ScanDetailedAsync(
        Stream source,
        long length,
        CancellationToken cancellationToken) =>
        ScanDetailedAsync(source, length, progressCallback: null, cancellationToken);

    /// <inheritdoc />
    public async Task<UploadScanResult> ScanDetailedAsync(
        Stream source,
        long length,
        Func<UploadScannerProgressUpdate, CancellationToken, ValueTask>? progressCallback,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(source);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var started = Stopwatch.GetTimestamp();

        if (progressCallback is not null)
        {
            await UploadComponentProgressHelper.InvokeCallbackSafelyAsync(
                progressCallback,
                new UploadScannerProgressUpdate(DefaultScannerName, UploadScannerStatus.InProgress),
                cancellationToken).ConfigureAwait(false);
        }

        UploadScanResult detailed;
        if (length <= 0 || length > MaximumFileBytes)
        {
            detailed = new UploadScanResult(
                TransferScanVerdict.Incomplete,
                DefaultScannerName,
                0,
                Duration: Stopwatch.GetElapsedTime(started),
                ErrorMessage: "Payload length is out of allowed scanner bounds.");
            await UploadComponentProgressHelper.ReportScanResultUpdatesAsync(
                DefaultScannerName,
                detailed,
                progressCallback,
                cancellationToken).ConfigureAwait(false);
            return detailed;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_timeout);
        var token = deadline.Token;

        try
        {
            var result = await _client.ScanStreamAsync(
                    source,
                    expectedLength: length,
                    options: _scanOptions,
                    cancellationToken: token)
                .ConfigureAwait(false);
            detailed = FileScanVerdictMapper.MapStreamDetailedResult(result, length, Stopwatch.GetElapsedTime(started));
        }
        catch (Exception error)
        {
            var verdict = FileScanVerdictMapper.MapTransportException(error, cancellationToken);
            detailed = FileScanVerdictMapper.CreateExceptionDetailedResult(
                DefaultScannerName,
                verdict,
                error,
                Stopwatch.GetElapsedTime(started));
        }

        await UploadComponentProgressHelper.ReportScanResultUpdatesAsync(
            DefaultScannerName,
            detailed,
            progressCallback,
            cancellationToken).ConfigureAwait(false);
        return detailed;
    }

    /// <inheritdoc />
    public async Task<TransferScanVerdict> ScanStagedFileAsync(
        StagedScanFile file,
        CancellationToken cancellationToken) =>
        (await ScanStagedFileDetailedAsync(file, cancellationToken).ConfigureAwait(false)).Verdict;

    /// <inheritdoc />
    public Task<UploadScanResult> ScanStagedFileDetailedAsync(
        StagedScanFile file,
        CancellationToken cancellationToken) =>
        ScanStagedFileDetailedAsync(file, progressCallback: null, cancellationToken);

    /// <inheritdoc />
    public async Task<UploadScanResult> ScanStagedFileDetailedAsync(
        StagedScanFile file,
        Func<UploadScannerProgressUpdate, CancellationToken, ValueTask>? progressCallback,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(file);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var started = Stopwatch.GetTimestamp();

        if (file.Length <= 0 || file.Length > MaximumFileBytes)
        {
            if (progressCallback is not null)
            {
                await UploadComponentProgressHelper.InvokeCallbackSafelyAsync(
                    progressCallback,
                    new UploadScannerProgressUpdate(DefaultScannerName, UploadScannerStatus.InProgress),
                    cancellationToken).ConfigureAwait(false);
            }

            var boundsResult = new UploadScanResult(
                TransferScanVerdict.Incomplete,
                DefaultScannerName,
                0,
                Duration: Stopwatch.GetElapsedTime(started),
                ErrorMessage: "Payload length is out of allowed scanner bounds.");
            await UploadComponentProgressHelper.ReportScanResultUpdatesAsync(
                DefaultScannerName,
                boundsResult,
                progressCallback,
                cancellationToken).ConfigureAwait(false);
            return boundsResult;
        }

        if (_stagedStoreName is not null)
        {
            if (progressCallback is not null)
            {
                await UploadComponentProgressHelper.InvokeCallbackSafelyAsync(
                    progressCallback,
                    new UploadScannerProgressUpdate(DefaultScannerName, UploadScannerStatus.InProgress),
                    cancellationToken).ConfigureAwait(false);
            }

            var referenceResult = await ScanReferenceDetailedAsync(
                    _stagedStoreName,
                    file.RelativePath,
                    expectedVersion: null,
                    expectedLength: file.Length,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            await UploadComponentProgressHelper.ReportScanResultUpdatesAsync(
                DefaultScannerName,
                referenceResult,
                progressCallback,
                cancellationToken).ConfigureAwait(false);
            return referenceResult;
        }

        await using var stream = new FileStream(
            file.FullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await ScanDetailedAsync(stream, file.Length, progressCallback, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Requests a server-side reference scan of an object already persisted in a configured FileScan payload store.
    /// </summary>
    public async Task<TransferScanVerdict> ScanReferenceAsync(
        string storeName,
        string objectKey,
        string? expectedVersion = null,
        long? expectedLength = null,
        CancellationToken cancellationToken = default) =>
        (await ScanReferenceDetailedAsync(
                storeName,
                objectKey,
                expectedVersion,
                expectedLength,
                cancellationToken)
            .ConfigureAwait(false)).Verdict;

    /// <summary>
    /// Requests a server-side reference scan and returns structured scan findings and engine metadata.
    /// </summary>
    public async Task<UploadScanResult> ScanReferenceDetailedAsync(
        string storeName,
        string objectKey,
        string? expectedVersion = null,
        long? expectedLength = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(storeName);
        ArgumentException.ThrowIfNullOrWhiteSpace(objectKey);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var started = Stopwatch.GetTimestamp();

        if (expectedLength is <= 0 || expectedLength > MaximumFileBytes)
        {
            return new UploadScanResult(
                TransferScanVerdict.Incomplete,
                DefaultScannerName,
                0,
                Duration: Stopwatch.GetElapsedTime(started),
                ErrorMessage: "Expected length is out of allowed scanner bounds.");
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_timeout);
        var token = deadline.Token;

        try
        {
            var result = await _client.ScanReferenceAsync(
                    new ScanReferenceRequest
                    {
                        StoreName = storeName.Trim(),
                        ObjectKey = objectKey.Trim(),
                        ExpectedVersion = string.IsNullOrWhiteSpace(expectedVersion) ? null : expectedVersion.Trim(),
                        ExpectedLength = expectedLength,
                        Options = _scanOptions,
                    },
                    token)
                .ConfigureAwait(false);
            return FileScanVerdictMapper.MapReferenceDetailedResult(
                result,
                expectedVersion,
                expectedLength,
                Stopwatch.GetElapsedTime(started));
        }
        catch (Exception error)
        {
            var verdict = FileScanVerdictMapper.MapTransportException(error, cancellationToken);
            return FileScanVerdictMapper.CreateExceptionDetailedResult(
                DefaultScannerName,
                verdict,
                error,
                Stopwatch.GetElapsedTime(started));
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _ownedServiceProvider?.Dispose();
    }

    internal static void ValidateOptions(
        FileScanUploadScannerOptions options,
        bool requireUrl)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaximumFileBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaximumFileBytes, UploadLimits.MaximumFileBytes);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.Timeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.Timeout, TimeSpan.FromHours(1));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.ConnectTimeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.ConnectTimeout, TimeSpan.FromMinutes(10));
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxRetryableContentBytes);

        if (requireUrl || !string.IsNullOrWhiteSpace(options.Url))
        {
            ValidateUrl(options.Url);
        }
    }

    internal static FileScanUploadScannerOptions CloneOptions(FileScanUploadScannerOptions options) => new()
    {
        Url = options.Url,
        MaximumFileBytes = options.MaximumFileBytes,
        Timeout = options.Timeout,
        ConnectTimeout = options.ConnectTimeout,
        MaxRetryableContentBytes = options.MaxRetryableContentBytes,
        ScanOptions = FileScanVerdictMapper.CloneScanOptions(options.ScanOptions),
        StagedStoreName = options.StagedStoreName,
        Authentication = CloneAuthentication(options.Authentication),
        ConfigureResilience = options.ConfigureResilience,
    };

    private static void ValidateUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ArgumentException("Configure a valid HTTP or HTTPS FileScan WebAPI URL.", nameof(url));
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException(
                $"Configured FileScan URL '{url}' must be an absolute HTTP or HTTPS URI.",
                nameof(url));
        }
    }

    private static void ApplyClientOptions(
        FileScanClientOptions target,
        FileScanUploadScannerOptions source)
    {
        target.Url = source.Url.Trim();
        target.Timeout = source.Timeout;
        target.ConnectTimeout = source.ConnectTimeout;
        target.MaxRetryableContentBytes = source.MaxRetryableContentBytes;
        target.Authentication = CloneAuthentication(source.Authentication) ?? new FileScanClientAuthenticationOptions();
    }

    private static FileScanClientAuthenticationOptions? CloneAuthentication(
        FileScanClientAuthenticationOptions? source) =>
        source is null
            ? null
            : new FileScanClientAuthenticationOptions
            {
                Enabled = source.Enabled,
                Authority = source.Authority,
                TenantId = source.TenantId,
                ClientId = source.ClientId,
                ClientSecret = source.ClientSecret,
                UseManagedIdentity = source.UseManagedIdentity,
                ManagedIdentityClientId = source.ManagedIdentityClientId,
                Scope = source.Scope,
                StaticBearerToken = source.StaticBearerToken,
            };
}
