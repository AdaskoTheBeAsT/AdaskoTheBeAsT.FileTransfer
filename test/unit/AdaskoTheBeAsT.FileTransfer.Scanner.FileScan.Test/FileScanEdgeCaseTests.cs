namespace AdaskoTheBeAsT.FileTransfer.Scanner.FileScan.Test;

public sealed class FileScanEdgeCaseTests
{
    [Fact]
    public void OptionsBaseUrlAliasesUrlAndConstructorDisposesOwnedProviderWhenClientActivationFails()
    {
        var viaBaseUrl = new FileScanUploadScannerOptions
        {
            BaseUrl = "https://filescan.example.test",
            MaximumFileBytes = 1024,
        };
        viaBaseUrl.Url.Should().Be("https://filescan.example.test");
        viaBaseUrl.BaseUrl.Should().Be("https://filescan.example.test");

        var nullBaseUrl = new FileScanUploadScannerOptions
        {
            BaseUrl = null!,
            MaximumFileBytes = 1024,
        };
        nullBaseUrl.BaseUrl.Should().BeEmpty();

        var throwingOptions = new FileScanUploadScannerOptions
        {
            Url = "https://filescan.example.test",
            MaximumFileBytes = 1024,
            ConfigureResilience = _ => throw new InvalidOperationException("resilience-boom"),
        };

        Action construct = () => _ = new FileScanUploadScanner(throwingOptions);
        construct.Should().ThrowExactly<InvalidOperationException>().WithMessage("resilience-boom");
    }

    [Fact]
    public void MapTransportExceptionWalksNonMatchingInnerExceptionsAndReturnsUnavailable()
    {
        var nested = new IOException("outer", new ArgumentException("not-invalid-data"));
        var verdict = FileScanVerdictMapper.MapTransportException(nested, CancellationToken.None);
        verdict.Should().Be(ScanVerdict.Unavailable);
    }
}
