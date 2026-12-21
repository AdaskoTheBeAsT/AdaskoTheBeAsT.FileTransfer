using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore.Test;

public sealed class AspNetCoreRemainingCoverageTests
{
    [Fact]
    public async Task ReceivingStreamLegacyReadAsyncAndUploadEndpointsTooLargeResultWorkAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var progressMock = new Mock<IUploadProgress>(MockBehavior.Strict);
        progressMock
            .Setup(p => p.ReportAsync(It.IsAny<UploadProgress>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask);

        using var inner = new MemoryStream(Encoding.UTF8.GetBytes("hello world"));
        using var receiving = new ReceivingStream(inner, inner.Length, progressMock.Object);
        var buf = new byte[5];
#pragma warning disable CA1835
        var read = await receiving.ReadAsync(buf, 0, 5, ct);
#pragma warning restore CA1835
        read.Should().Be(5);
        Encoding.UTF8.GetString(buf).Should().Be("hello");

        var tooLargeResult = UploadEndpoints.ToResult(new UploadRejectedException(UploadError.TooLarge, "too large"));
        var ctx = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
        };
        ctx.Response.Body = new MemoryStream();
        await tooLargeResult.ExecuteAsync(ctx);
        ctx.Response.StatusCode.Should().Be(StatusCodes.Status413PayloadTooLarge);
    }
}
