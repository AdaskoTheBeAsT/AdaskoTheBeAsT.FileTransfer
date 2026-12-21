namespace AdaskoTheBeAsT.FileTransfer.AspNetCore.IntegrationTest;

internal sealed class NamedStubScanner(
    string scannerName,
    ScanVerdict verdict = ScanVerdict.Clean,
    string? rulesVersion = null) :
    IDetailedUploadScanner,
    INamedUploadScanner
{
    public string ScannerName => scannerName;

    public long MaximumFileBytes => 64 * 1024 * 1024;

    public Task<ScanVerdict> ScanAsync(
        Stream source,
        long length,
        CancellationToken cancellationToken) =>
        Task.FromResult(verdict);

    public Task<UploadScanResult> ScanDetailedAsync(
        Stream source,
        long length,
        CancellationToken cancellationToken) =>
        Task.FromResult(
            new UploadScanResult(
                verdict,
                scannerName,
                length,
                Engines:
                [
                    new UploadScanEngineOutcome(
                        scannerName,
                        verdict,
                        length,
                        RulesOrDatabaseVersion: rulesVersion,
                        Duration: TimeSpan.FromMilliseconds(5)),
                ],
                RulesOrDatabaseVersion: rulesVersion,
                Duration: TimeSpan.FromMilliseconds(5)));
}
