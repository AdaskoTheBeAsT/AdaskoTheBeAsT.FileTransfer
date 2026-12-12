using System.Text;
using AdaskoTheBeAsT.FileScan.Contracts;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace AdaskoTheBeAsT.FileTransfer.Scanner.FileScan.IntegrationTest;

public sealed class FileScanHttpWireIntegrationTests
{
    [Fact]
    public async Task StreamsExactBytesToFileScanEndpointAndMapsVerdictsAndOptions()
    {
        using var server = WireMockServer.Start();
        var payload = Encoding.UTF8.GetBytes(new string('X', 150_000));

        // 1. Clean response with exact scannedBytes + forwarded query options.
        server.Given(
                Request.Create()
                    .WithPath("/api/v1/filescan/scan")
                    .UsingPost()
                    .WithParam("fastScan", "true")
                    .WithParam("includeMetadata", "false"))
            .RespondWith(
                Response.Create()
                    .WithStatusCode(200)
                    .WithHeader("Content-Type", "application/json")
                    .WithBody(
                        $$"""{"verdict":"Clean","scannedBytes":{{payload.Length}},"durationMilliseconds":1.5,"engines":[]}"""));

        using var scanner = new FileScanUploadScanner(
            new FileScanUploadScannerOptions
            {
                Url = server.Url!,
                MaximumFileBytes = 500_000,
                Timeout = TimeSpan.FromSeconds(10),
                ScanOptions = new ScanEngineOptions
                {
                    FastScan = true,
                    IncludeMetadata = false,
                },
                ConfigureResilience = r => r.Retry.MaxRetryAttempts = 1,
            });

        using (var source = new MemoryStream(payload, writable: false))
        {
            var verdict = await scanner.ScanAsync(source, payload.Length, TestContext.Current.CancellationToken);
            verdict.Should().Be(ScanVerdict.Clean);
        }

        var logged = server.LogEntries.Should().ContainSingle().Which;
        logged.RequestMessage.Should().NotBeNull();
        logged.RequestMessage!.BodyAsBytes.Should().Equal(payload);

        // 2. Infected response -> Infected.
        server.Reset();
        server.Given(Request.Create().WithPath("/api/v1/filescan/scan").UsingPost())
            .RespondWith(
                Response.Create()
                    .WithStatusCode(200)
                    .WithHeader("Content-Type", "application/json")
                    .WithBody("""{"verdict":"Infected","scannedBytes":10,"durationMilliseconds":0.8,"engines":[]}"""));

        using (var infected = new MemoryStream("0123456789"u8.ToArray()))
        {
            (await scanner.ScanAsync(infected, 10, TestContext.Current.CancellationToken)).Should()
                .Be(ScanVerdict.Infected);
        }

        // 3. Partial scannedBytes on Clean response -> Incomplete (fail closed).
        server.Reset();
        server.Given(Request.Create().WithPath("/api/v1/filescan/scan").UsingPost())
            .RespondWith(
                Response.Create()
                    .WithStatusCode(200)
                    .WithHeader("Content-Type", "application/json")
                    .WithBody("""{"verdict":"Clean","scannedBytes":4,"durationMilliseconds":0.5,"engines":[]}"""));

        using (var partial = new MemoryStream("0123456789"u8.ToArray()))
        {
            (await scanner.ScanAsync(partial, 10, TestContext.Current.CancellationToken)).Should()
                .Be(ScanVerdict.Incomplete);
        }

        // 4. HTTP 413 Payload Too Large -> Incomplete.
        server.Reset();
        server.Given(Request.Create().WithPath("/api/v1/filescan/scan").UsingPost())
            .RespondWith(
                Response.Create().WithStatusCode(413).WithBody("""{"title":"Payload too large","status":413}"""));

        using (var tooLarge = new MemoryStream("0123456789"u8.ToArray()))
        {
            (await scanner.ScanAsync(tooLarge, 10, TestContext.Current.CancellationToken)).Should()
                .Be(ScanVerdict.Incomplete);
        }

        // 5. HTTP 503 Service Unavailable -> Unavailable.
        server.Reset();
        server.Given(Request.Create().WithPath("/api/v1/filescan/scan").UsingPost())
            .RespondWith(
                Response.Create().WithStatusCode(503).WithBody("""{"title":"Worker unavailable","status":503}"""));

        using (var unavail = new MemoryStream("0123456789"u8.ToArray()))
        {
            (await scanner.ScanAsync(unavail, 10, TestContext.Current.CancellationToken)).Should()
                .Be(ScanVerdict.Unavailable);
        }
    }

    [Fact]
    public async Task RejectsStreamLengthMismatchAsIncompleteAndBoundsSlowServerWithTimeout()
    {
        using var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/api/v1/filescan/scan").UsingPost())
            .RespondWith(
                Response.Create()
                    .WithStatusCode(200)
                    .WithHeader("Content-Type", "application/json")
                    .WithBody("""{"verdict":"Clean","scannedBytes":5,"durationMilliseconds":0.5,"engines":[]}"""));

        using var scanner = new FileScanUploadScanner(
            new FileScanUploadScannerOptions
            {
                Url = server.Url!,
                MaximumFileBytes = 1024,
                Timeout = TimeSpan.FromSeconds(5),
                ConfigureResilience = r => r.Retry.MaxRetryAttempts = 1,
            });

        // Shorter than declared length -> Incomplete.
        using (var shortStream = new MemoryStream("abc"u8.ToArray()))
        {
            (await scanner.ScanAsync(shortStream, 5, TestContext.Current.CancellationToken)).Should()
                .Be(ScanVerdict.Incomplete);
        }

        // Longer than declared length -> Incomplete.
        using (var longStream = new MemoryStream("abcdefg"u8.ToArray()))
        {
            (await scanner.ScanAsync(longStream, 5, TestContext.Current.CancellationToken)).Should()
                .Be(ScanVerdict.Incomplete);
        }

        // Slow server exceeds scanner deadline -> Unavailable.
        server.Reset();
        server.Given(Request.Create().WithPath("/api/v1/filescan/scan").UsingPost())
            .RespondWith(
                Response.Create()
                    .WithStatusCode(200)
                    .WithDelay(TimeSpan.FromSeconds(5))
                    .WithHeader("Content-Type", "application/json")
                    .WithBody("""{"verdict":"Clean","scannedBytes":5,"durationMilliseconds":0.5,"engines":[]}"""));

        using var fastTimeoutScanner = new FileScanUploadScanner(
            new FileScanUploadScannerOptions
            {
                Url = server.Url!,
                MaximumFileBytes = 1024,
                Timeout = TimeSpan.FromMilliseconds(400),
                ConfigureResilience = r => r.Retry.MaxRetryAttempts = 1,
            });

        using var delayed = new MemoryStream("hello"u8.ToArray());
        (await fastTimeoutScanner.ScanAsync(delayed, 5, TestContext.Current.CancellationToken)).Should()
            .Be(ScanVerdict.Unavailable);
    }

    [Fact]
    public async Task ScanReferenceVerifiesVersionAndMapsVerdictsOverHttp()
    {
        using var server = WireMockServer.Start();
        var token = TestContext.Current.CancellationToken;

        server.Given(Request.Create().WithPath("/api/v1/filescan/scan/reference").UsingPost())
            .RespondWith(
                Response.Create()
                    .WithStatusCode(200)
                    .WithHeader("Content-Type", "application/json")
                    .WithBody(
                        """{"storeName":"staging","objectKey":"a/doc.bin","scannedVersion":"etag-1","scannedBytes":64,"verdict":"Clean","engines":[]}"""));

        using var scanner = new FileScanUploadScanner(
            new FileScanUploadScannerOptions
            {
                Url = server.Url!,
                MaximumFileBytes = 1024,
                Timeout = TimeSpan.FromSeconds(5),
                ConfigureResilience = r => r.Retry.MaxRetryAttempts = 1,
            });

        (await scanner.ScanReferenceAsync("staging", "a/doc.bin", "etag-1", 64, token)).Should()
            .Be(ScanVerdict.Clean);
        (await scanner.ScanReferenceAsync("staging", "a/doc.bin", "etag-other", 64, token)).Should()
            .Be(ScanVerdict.Incomplete);
    }
}
