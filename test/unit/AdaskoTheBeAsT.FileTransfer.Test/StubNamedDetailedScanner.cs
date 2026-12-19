namespace AdaskoTheBeAsT.FileTransfer.Test;

internal sealed class StubNamedDetailedScanner(
    string scannerName,
    Func<Stream, long, CancellationToken, Task<UploadScanResult>> scan,
    long maximumFileBytes = 1024 * 1024) :
    IDetailedUploadScanner,
    INamedUploadScanner
{
    public string ScannerName => scannerName;

    public long MaximumFileBytes => maximumFileBytes;

    public async Task<ScanVerdict> ScanAsync(
        Stream source,
        long length,
        CancellationToken cancellationToken) =>
        (await ScanDetailedAsync(source, length, cancellationToken).ConfigureAwait(false)).Verdict;

    public Task<UploadScanResult> ScanDetailedAsync(
        Stream source,
        long length,
        CancellationToken cancellationToken) =>
        scan(source, length, cancellationToken);
}
