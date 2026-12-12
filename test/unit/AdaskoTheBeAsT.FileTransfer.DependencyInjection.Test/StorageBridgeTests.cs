using System.Text;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using AdaskoTheBeAsT.Storage.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection.Test;

public sealed class StorageBridgeTests
{
    [Fact]
    public async Task AddNamedStorageTargetBridgesLayer0StoreForUploadAndRangeDownloadAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var fakeStore = new InMemoryLayer0Store("archive");

        var services = new ServiceCollection();
        services.AddStorageStore(fakeStore);
        services.AddFileTransfer(ft => ft.AddNamedStorageTarget("archive"));

        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var upload = provider.GetRequiredKeyedService<IUploadStorage>("archive");
        var download = provider.GetRequiredKeyedService<IDownloadStorage>("archive");

        var key = Guid.NewGuid().ToString("N");
        var bytes = Encoding.UTF8.GetBytes("Layer 0 bridged payload");
        var validated = new ValidatedUpload(key, new IncomingUpload("file", "sample.txt"), "text/plain", bytes.Length);
        await using var src = new MemoryStream(bytes);
        var receipt = await upload.StoreAsync(validated, src, ct);

        receipt.Id.Should().Be(key);
        receipt.Version.Should().Be("\"v1\"");

        await using var dl = await download.OpenReadAsync(
            receipt,
            new DownloadRange(0, 6),
            matchVersion: true,
            cancellationToken: ct);
        dl.IsPartial.Should().BeTrue();
        using var reader = new StreamReader(dl.Content, Encoding.UTF8);
        (await reader.ReadToEndAsync(ct)).Should().Be("Layer 0");

        await upload.DeleteAsync(receipt, ct);
        Func<Task> readDeleted = async () => await download.OpenReadAsync(receipt, cancellationToken: ct);
        (await readDeleted.Should().ThrowExactlyAsync<DownloadFailedException>())
            .Which.Error.Should().Be(DownloadError.NotFound);
    }

    private sealed class InMemoryLayer0Store(string storeName) : IWriteStorage, IReadStorage
    {
        private readonly Dictionary<string, (byte[] Data, string ContentType, string Version)> _items = new(
            StringComparer.Ordinal);

        public string StoreName { get; } = storeName;

        public string ProviderName => "InMemory";

        public Task<StorageObjectMetadata> GetMetadataAsync(
            string objectKey,
            CancellationToken cancellationToken = default)
        {
            if (!_items.TryGetValue(objectKey, out var item))
            {
                throw new StorageException(StorageError.NotFound, "Missing", StoreName, objectKey);
            }

            return Task.FromResult(
                new StorageObjectMetadata(StoreName, objectKey, item.Data.Length, item.ContentType, item.Version));
        }

        public Task<StorageReadResult> OpenReadAsync(
            StorageReadRequest request,
            CancellationToken cancellationToken = default)
        {
            if (!_items.TryGetValue(request.ObjectKey, out var item))
            {
                throw new StorageException(StorageError.NotFound, "Missing", StoreName, request.ObjectKey);
            }

            if (request.IfMatch is not null && !string.Equals(request.IfMatch, item.Version, StringComparison.Ordinal))
            {
                throw new StorageException(StorageError.PreconditionFailed, "Mismatch", StoreName, request.ObjectKey);
            }

            if (request.Range is { } r)
            {
                var cr = StorageRangeHelper.ResolveRange(item.Data.Length, r, StoreName, request.ObjectKey);
                return Task.FromResult(
                    new StorageReadResult(
                        new MemoryStream(item.Data, (int)cr.From, (int)cr.Length, writable: false),
                        length: cr.Length,
                        contentType: item.ContentType,
                        version: item.Version,
                        contentRange: cr,
                        supportsRange: true));
            }

            return Task.FromResult(
                new StorageReadResult(
                    new MemoryStream(item.Data, writable: false),
                    length: item.Data.Length,
                    contentType: item.ContentType,
                    version: item.Version,
                    supportsRange: true));
        }

        public async Task<StorageWriteReceipt> WriteAsync(
            StorageWriteRequest request,
            Stream source,
            CancellationToken cancellationToken = default)
        {
            await using var ms = new MemoryStream();
            await source.CopyToAsync(ms, cancellationToken);
            _items[request.ObjectKey] = (ms.ToArray(), request.ContentType, "\"v1\"");
            return new StorageWriteReceipt(request.ObjectKey, "\"v1\"");
        }

        public Task DeleteAsync(
            StorageWriteReceipt receipt,
            CancellationToken cancellationToken = default)
        {
            _items.Remove(receipt.Id);
            return Task.CompletedTask;
        }
    }
}
