using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Source.Multipart.Test;

public sealed class MultipartCoverageTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"uploads-mp-cov-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void LimitedRequestStreamCoversPropertiesSyncReadsUnsupportedOpsAndLimitOverflow()
    {
        using var inner = new MemoryStream(Encoding.UTF8.GetBytes("0123456789"));
        using var limited = new LimitedRequestStream(inner, limit: 5);

        limited.CanRead.Should().BeTrue();
        limited.CanSeek.Should().BeFalse();
        limited.CanWrite.Should().BeFalse();
        Action getLength = () => _ = limited.Length;
        getLength.Should().ThrowExactly<NotSupportedException>();
        Action getPos = () => _ = limited.Position;
        getPos.Should().ThrowExactly<NotSupportedException>();
        Action setPos = () => limited.Position = 0;
        setPos.Should().ThrowExactly<NotSupportedException>();
        Action flush = limited.Flush;
        flush.Should().ThrowExactly<NotSupportedException>();
        Action seek = () => limited.Seek(0, SeekOrigin.Begin);
        seek.Should().ThrowExactly<NotSupportedException>();
        Action setLength = () => limited.SetLength(1);
        setLength.Should().ThrowExactly<NotSupportedException>();
        Action write = () => limited.Write(new byte[1], 0, 1);
        write.Should().ThrowExactly<NotSupportedException>();

        var buf = new byte[4];
        limited.Read(buf, 0, 2).Should().Be(2);
        limited.Read(buf.AsSpan(0, 3)).Should().Be(3);

        // Reading 1 more byte exceeds limit=5
        Action overflowSync = () => _ = limited.Read(buf, 0, 1);
        overflowSync.Should().ThrowExactly<MultipartUploadException>()
            .Which.Error.Should().Be(MultipartUploadError.RequestTooLarge);
    }

    [Fact]
    public async Task LimitedRequestStreamCoversLegacyAsyncReadAndOverflowAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var inner = new MemoryStream(Encoding.UTF8.GetBytes("0123456789"));
        using var limited = new LimitedRequestStream(inner, limit: 2);
        var buf = new byte[4];

#pragma warning disable CA1835
        (await limited.ReadAsync(buf, 0, 2, ct)).Should().Be(2);
        Func<Task> overflowAsync = () => limited.ReadAsync(buf, 0, 1, ct);
#pragma warning restore CA1835
        (await overflowAsync.Should().ThrowExactlyAsync<MultipartUploadException>())
            .Which.Error.Should().Be(MultipartUploadError.RequestTooLarge);
    }

    [Fact]
    public async Task MultipartUploadReaderCoversLinkedCancellationBoundariesMalformedBodyAndInvalidDispositionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var reader = new MultipartUploadReader();
        var storage = new DirectoryMultipartUploadStorage(_root);

        // 1. Linked cancellation token (distinct RequestAborted and caller token)
        using (var form = new MultipartFormDataContent())
        using (var fieldContent = new StringContent("val"))
        using (var abortedCts = new CancellationTokenSource())
        {
            form.Add(fieldContent, "field");
            var ctx = new DefaultHttpContext { RequestAborted = abortedCts.Token };
            ctx.Request.ContentType = form.Headers.ContentType!.ToString();
            ctx.Request.Body = await form.ReadAsStreamAsync(ct);
            ctx.Request.ContentLength = ctx.Request.Body.Length;

            var result = await reader.ReadAsync(ctx.Request, storage, cancellationToken: ct);
            result.Fields.Should().ContainSingle();
        }

        // 2. Non-multipart Content-Type -> UnsupportedMediaType
        var jsonReq = new DefaultHttpContext().Request;
        jsonReq.ContentType = "application/json";
        jsonReq.Body = new MemoryStream(Encoding.UTF8.GetBytes("{}"));
        Func<Task> actJson = () => reader.ReadAsync(jsonReq, storage, cancellationToken: ct);
        (await actJson.Should().ThrowExactlyAsync<MultipartUploadException>())
            .Which.Error.Should().Be(MultipartUploadError.UnsupportedMediaType);

        // 3. Invalid boundary (missing, >70 chars, trailing space, invalid character)
        string[] badContentTypes =
        [
            "multipart/form-data",
            $"multipart/form-data; boundary={new string('a', 71)}",
            "multipart/form-data; boundary=\"abc \"",
            "multipart/form-data; boundary=\"bad@char\"",
        ];
        foreach (var badCt in badContentTypes)
        {
            var badReq = new DefaultHttpContext().Request;
            badReq.ContentType = badCt;
            badReq.Body = new MemoryStream([]);
            Func<Task> actBad = () => reader.ReadAsync(badReq, storage, cancellationToken: ct);
            (await actBad.Should().ThrowExactlyAsync<MultipartUploadException>())
                .Which.Error.Should().Be(MultipartUploadError.InvalidMultipart);
        }

        // 4. IOException while reading body -> InvalidMultipart
        var ioReq = new DefaultHttpContext().Request;
        ioReq.ContentType = "multipart/form-data; boundary=abc";
        ioReq.Body = new ThrowingMultipartBodyStream();
        Func<Task> actIo = () => reader.ReadAsync(ioReq, storage, cancellationToken: ct);
        (await actIo.Should().ThrowExactlyAsync<MultipartUploadException>())
            .Which.Error.Should().Be(MultipartUploadError.InvalidMultipart);

        // 5. Section with invalid Content-Disposition (missing name) -> InvalidMultipart
        const string bodyText = "--abc\r\nContent-Disposition: attachment\r\n\r\nhello\r\n--abc--\r\n";
        var dispReq = new DefaultHttpContext().Request;
        dispReq.ContentType = "multipart/form-data; boundary=abc";
        dispReq.Body = new MemoryStream(Encoding.UTF8.GetBytes(bodyText));
        dispReq.ContentLength = dispReq.Body.Length;
        Func<Task> actDisp = () => reader.ReadAsync(dispReq, storage, cancellationToken: ct);
        (await actDisp.Should().ThrowExactlyAsync<MultipartUploadException>())
            .Which.Error.Should().Be(MultipartUploadError.InvalidMultipart);
    }

    [Fact]
    public async Task MultipartExtensionsDirectoryStorageAndSourceConstructorsCoverRemainingBranchesAsync()
    {
        var ct = TestContext.Current.CancellationToken;

        // AddMultipartUploads
        var services = new ServiceCollection();
        services.AddMultipartUploads("standalone");
        using (var sp = services.BuildServiceProvider(validateScopes: true))
        {
            sp.GetRequiredKeyedService<MultipartUploadReader>("standalone").Should().NotBeNull();
        }

        Action nullServices = () => ((IServiceCollection)null!).AddMultipartUploads("standalone");
        nullServices.Should().ThrowExactly<ArgumentNullException>();
        Action emptyName = () => services.AddMultipartUploads(" ");
        emptyName.Should().ThrowExactly<ArgumentException>();

        // DirectoryMultipartUploadStorage invalid key & DirectoryNotFoundException
        var missingDir = Path.Combine(_root, "does-not-exist");
        var storage = new DirectoryMultipartUploadStorage(missingDir);
        Func<Task> badKey = () => storage.DeleteAsync("not-a-guid", ct).AsTask();
        await badKey.Should().ThrowExactlyAsync<ArgumentException>();
        await storage.DeleteAsync(Guid.NewGuid().ToString("N"), ct);

        // StreamingMultipartUploadSource convenience constructor
        var defaultSource = new StreamingMultipartUploadSource();
        defaultSource.DefaultLimits.Should().NotBeNull();
        var customSource = new StreamingMultipartUploadSource(
            new StreamingMultipartUploadSourceOptions { AllowFileSizeManifest = false });
        customSource.DefaultLimits.Should().NotBeNull();
    }
}
