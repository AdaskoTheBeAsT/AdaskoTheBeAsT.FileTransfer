using AdaskoTheBeAsT.FileScan.Abstractions;
using AdaskoTheBeAsT.FileScan.Contracts;

namespace AdaskoTheBeAsT.FileTransfer.Scanner.FileScan.Test;

internal sealed class StubScanEngine(
    string engineName = "stub-engine",
    long maxBytes = 1024 * 1024) : IScanEngine
{
    public string EngineName => engineName;

    public long MaximumFileBytes => maxBytes;

    public bool SupportsTrustedLocalFilePath => false;

    public Task<ScanEngineHealth> CheckHealthAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new ScanEngineHealth(engineName, IsHealthy: true));

    public Task<ScanEngineResult> ScanStreamAsync(
        Stream source,
        long? expectedLength = null,
        ScanEngineOptions? options = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(
            new ScanEngineResult(
                engineName,
                AdaskoTheBeAsT.FileScan.Contracts.ScanVerdict.Clean,
                expectedLength ?? 0,
                "1.0",
                "rules-1",
                [],
                Duration: TimeSpan.FromMilliseconds(2)));

    public Task<ScanEngineResult> ScanLocalFileAsync(
        string trustedCanonicalPath,
        long expectedLength,
        ScanEngineOptions? options = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(
            new ScanEngineResult(
                engineName,
                AdaskoTheBeAsT.FileScan.Contracts.ScanVerdict.Clean,
                expectedLength,
                "1.0",
                "rules-1",
                [],
                Duration: TimeSpan.FromMilliseconds(2)));
}
