using System.Xml;

namespace AdaskoTheBeAsT.FileTransfer.Detector.ManagedCodeMimeTypes.Test;

public sealed class ManagedCodeMimeTypesEdgeCaseTests
{
    [Fact]
    public async Task DetectResultHandlesEmptyOrUnrecognizedContentAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var detector = new ManagedCodeMimeTypesUploadMimeDetector();

        using var empty = new MemoryStream([]);
        var result = await detector.DetectResultAsync(empty, "sample.bin", ct);
        result.MimeType.Should().BeNull();
        result.Extension.Should().BeNull();
        result.ExtensionMatchesMimeType.Should().BeFalse();

        var bufferResult = detector.DetectResult([], 0, "sample.bin");
        bufferResult.MimeType.Should().BeNull();
    }

    [Fact]
    public async Task DetectAsyncReturnsNullForMalformedFormatExceptionsAndPropagatesUnexpectedExceptionsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var detector = new ManagedCodeMimeTypesUploadMimeDetector();

        Func<Exception>[] malformedFactories =
        [
            static () => new InvalidDataException("bad data"),
            static () => new EndOfStreamException("eof"),
            static () => new XmlException("bad xml"),
            static () => new NotSupportedException("unsupported"),
            static () => CreateOutOfRange(0),
        ];

        foreach (var factory in malformedFactories)
        {
            using var throwing = new ThrowingSeekableStream(factory);
            (await detector.DetectAsync(throwing, ct)).Should().BeNull();
        }

        using var unexpected = new ThrowingSeekableStream(static () => new InvalidOperationException("unexpected"));
        Func<Task> detect = () => detector.DetectAsync(unexpected, ct).AsTask();
        await detect.Should().ThrowExactlyAsync<InvalidOperationException>().WithMessage("unexpected");
    }

    private static ArgumentOutOfRangeException CreateOutOfRange(int offset) =>
        new(nameof(offset), offset, "Simulated out-of-range offset.");
}
