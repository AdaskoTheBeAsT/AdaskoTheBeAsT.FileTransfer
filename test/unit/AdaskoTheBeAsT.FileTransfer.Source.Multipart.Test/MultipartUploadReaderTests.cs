using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Source.Multipart.Test;

public sealed class MultipartUploadReaderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"uploads-multipart-{Guid.NewGuid():N}");

    [Fact]
    public async Task StoresFilesUnderGeneratedKeysAndPreservesDuplicateFields()
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("one"), "label");
        form.Add(new ByteArrayContent([1, 2, 3]), "files", "client.txt");
        form.Add(new StringContent("two"), "label");
        var token = TestContext.Current.CancellationToken;
        var request = await CreateRequestAsync(form, token);

        var result = await new MultipartUploadReader().ReadAsync(
            request,
            new DirectoryMultipartUploadStorage(_root),
            cancellationToken: token);

        var file = result.Files.Should().ContainSingle().Which;
        file.Metadata.FieldName.Should().Be("files");
        file.Metadata.FileName.Should().Be("client.txt");
        file.Length.Should().Be(3);
        Guid.TryParseExact(file.StorageKey, "N", out _).Should().BeTrue();
        (await File.ReadAllBytesAsync(Path.Combine(_root, file.StorageKey), token)).Should().Equal(1, 2, 3);
        result.Fields.Should().Equal(new MultipartFormField("label", "one"), new MultipartFormField("label", "two"));
    }

    [Fact]
    public async Task RemovesAllFilesWhenALaterSectionExceedsItsLimit()
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent([1, 2, 3]), "files", "first.txt");
        form.Add(new ByteArrayContent([1, 2, 3, 4]), "files", "too-big.txt");
        var token = TestContext.Current.CancellationToken;
        var request = await CreateRequestAsync(form, token);

        Func<Task> read = () => new MultipartUploadReader().ReadAsync(
            request,
            new DirectoryMultipartUploadStorage(_root),
            new MultipartUploadOptions { MaxFileBytes = 3 },
            cancellationToken: token);

        var failure = await read.Should().ThrowExactlyAsync<MultipartUploadException>();
        failure.Which.Error.Should().Be(MultipartUploadError.FileTooLarge);
        Directory.EnumerateFileSystemEntries(_root).Should().BeEmpty();
    }

    [Fact]
    public void AddStreamingMultipartSourceRegistersKeyedSourceAndRejectsDuplicates()
    {
        var services = new ServiceCollection();
        services.AddFileTransfer(ft =>
            ft.AddStreamingMultipartSource("streaming", o => o.AllowFileSizeManifest = true));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        provider.GetRequiredKeyedService<IHttpUploadSource>("streaming").Should()
            .BeOfType<StreamingMultipartUploadSource>();

        Action duplicate = () => services.AddFileTransfer(ft => ft.AddStreamingMultipartSource("streaming"));
        duplicate.Should().ThrowExactly<InvalidOperationException>().WithMessage("*source*'streaming'*");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static async Task<HttpRequest> CreateRequestAsync(
        MultipartFormDataContent form,
        CancellationToken token)
    {
        var request = new DefaultHttpContext().Request;
        request.ContentType = form.Headers.ContentType!.ToString();
        request.Body = await form.ReadAsStreamAsync(token);
        request.ContentLength = request.Body.Length;
        return request;
    }
}
