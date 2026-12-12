using System.Buffers;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Source.Grpc;

/// <summary>Execution parameters for streaming a stored file out through a gRPC server-streaming RPC.</summary>
public sealed class GrpcDownloadExecutionOptions
{
    /// <summary>Registered name of the <see cref="IDownloadStorage"/> (or <see cref="IUploadStorage"/>) target.</summary>
    public required string TargetName { get; init; }

    /// <summary>Storage identifier returned in <see cref="StorageReceipt.Id"/>.</summary>
    public required string Id { get; init; }

    /// <summary>Optional inclusive byte range to stream.</summary>
    public DownloadRange? Range { get; init; }

    /// <summary>Optional version/ETag precondition.</summary>
    public string? IfMatch { get; init; }

    /// <summary>Chunk size in bytes per gRPC response message (defaults to 64 KiB).</summary>
    public int ChunkSizeBytes { get; init; } = 64 * 1024;
}

/// <summary>Streams files from a named FileTransfer storage target to a gRPC <see cref="IServerStreamWriter{T}"/>.</summary>
public interface IGrpcDownloadExecutor
{
    /// <summary>
    /// Opens a streaming download from the named target and writes metadata and data chunks directly to
    /// <paramref name="responseStream"/> without buffering the file in memory.
    /// </summary>
    Task<DownloadMetadata> ExecuteAsync<TResponse>(
        IServerStreamWriter<TResponse> responseStream,
        GrpcDownloadExecutionOptions options,
        Func<DownloadResult, TResponse?> createMetadataMessage,
        Func<ReadOnlyMemory<byte>, TResponse> createChunkMessage,
        IProgress<long>? progress = null,
        CancellationToken cancellationToken = default);
}

internal sealed class GrpcDownloadExecutor(IServiceProvider services) : IGrpcDownloadExecutor
{
    public async Task<DownloadMetadata> ExecuteAsync<TResponse>(
        IServerStreamWriter<TResponse> responseStream,
        GrpcDownloadExecutionOptions options,
        Func<DownloadResult, TResponse?> createMetadataMessage,
        Func<ReadOnlyMemory<byte>, TResponse> createChunkMessage,
        IProgress<long>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(responseStream);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.TargetName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Id);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.ChunkSizeBytes);
        ArgumentNullException.ThrowIfNull(createMetadataMessage);
        ArgumentNullException.ThrowIfNull(createChunkMessage);

        var storage = services.GetKeyedService<IDownloadStorage>(options.TargetName)
                      ?? throw new InvalidOperationException(
                          $"No download target ({nameof(IDownloadStorage)}) is registered with the name '{options.TargetName}'.");

        DownloadResult download;
        try
        {
            download = await storage.OpenReadAsync(
                new DownloadRequest(options.Id, options.Range, options.IfMatch),
                cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            throw new DownloadFailedException(DownloadError.InvalidRequest, "Invalid file identifier.", ex);
        }

        await using (download.ConfigureAwait(false))
        {
            if (createMetadataMessage(download) is { } metadataMessage)
            {
                await responseStream.WriteAsync(metadataMessage, cancellationToken).ConfigureAwait(false);
            }

            var buffer = ArrayPool<byte>.Shared.Rent(options.ChunkSizeBytes);
            try
            {
                long copied = 0;
                while (await download.Content.ReadAsync(buffer.AsMemory(0, options.ChunkSizeBytes), cancellationToken)
                           .ConfigureAwait(false) is > 0 and var count)
                {
                    await responseStream.WriteAsync(
                        createChunkMessage(buffer.AsMemory(0, count)),
                        cancellationToken).ConfigureAwait(false);
                    copied += count;
                    progress?.Report(copied);
                }

                return new DownloadMetadata(
                    download.Length,
                    download.ContentType,
                    download.Version,
                    download.LastModified,
                    download.ContentRange,
                    download.SupportsRange,
                    copied);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }
    }
}
