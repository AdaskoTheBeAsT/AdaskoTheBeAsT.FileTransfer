using System.Text;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Source.Grpc;

internal sealed class GrpcUploadExecutor(IServiceProvider services) : IGrpcUploadExecutor
{
    public async Task<UploadBatchResult> ExecuteAsync<TMessage>(
        IAsyncStreamReader<TMessage> requestStream,
        GrpcUploadExecutionOptions options,
        Func<TMessage, GrpcUploadFrame> readFrame,
        IUploadProgress? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requestStream);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(readFrame);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.PipelineName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.TargetName);
        options.Limits?.Validate();

        var pipeline = services.GetRequiredKeyedService<UploadPipeline>(options.PipelineName);
        var target = services.GetRequiredKeyedService<IUploadStorage>(options.TargetName);
        var configuredLimits = options.Limits ?? new UploadLimits();

        return await pipeline.RunAsync(
            (
                workspace,
                ct) => ReceiveAsync(requestStream, workspace, readFrame, progress, ct),
            target,
            configuredLimits,
            progress,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<UploadField>> ReceiveAsync<TMessage>(
        IAsyncStreamReader<TMessage> requestStream,
        UploadWorkspace workspace,
        Func<TMessage, GrpcUploadFrame> readFrame,
        IUploadProgress? progress,
        CancellationToken cancellationToken)
    {
        var fields = new List<UploadField>();
        Stream? activeWriter = null;
        var activeFileNumber = 0;
        long activeFileWritten = 0;
        long? activeDeclaredLength = null;
        long totalReceivedBytes = 0;

        try
        {
            while (await requestStream.MoveNext(cancellationToken).ConfigureAwait(false))
            {
                var frame = readFrame(requestStream.Current);

                if (frame.Field is { } field)
                {
                    if (fields.Count >= workspace.Limits.MaxFields)
                    {
                        throw new UploadRejectedException(UploadError.InvalidUpload, "Too many metadata fields.");
                    }

                    var fieldByteCount =
                        Encoding.UTF8.GetByteCount(field.Name) + Encoding.UTF8.GetByteCount(field.Value);
                    if (fieldByteCount > workspace.Limits.MaxFieldBytes)
                    {
                        throw new UploadRejectedException(
                            UploadError.TooLarge,
                            "Metadata field exceeds the configured byte limit.");
                    }

                    fields.Add(field);
                }

                if (frame.FileStart is { } start)
                {
                    await CloseActiveFileAsync(activeWriter, activeFileWritten, activeDeclaredLength)
                        .ConfigureAwait(false);
                    activeWriter = null;

                    if (frame.DeclaredLength is < 0)
                    {
                        throw new UploadRejectedException(
                            UploadError.InvalidUpload,
                            "Declared file length must be positive.");
                    }

                    if (frame.DeclaredLength is > 0 and var declared)
                    {
                        if (declared > workspace.Limits.MaxFileBytes)
                        {
                            throw new UploadRejectedException(
                                UploadError.TooLarge,
                                "Declared file length exceeds the maximum allowed file size.");
                        }

                        activeDeclaredLength = declared;
                    }
                    else
                    {
                        activeDeclaredLength = null;
                    }

                    (_, activeWriter) = workspace.CreateFile(start);
                    activeFileNumber++;
                    activeFileWritten = 0;
                    await UploadPipeline.ReportAsync(
                        progress,
                        new UploadProgress(UploadStage.Receiving, activeFileNumber, 0, activeDeclaredLength),
                        cancellationToken).ConfigureAwait(false);
                }

                if (!frame.Data.IsEmpty)
                {
                    if (activeWriter is null)
                    {
                        throw new UploadRejectedException(
                            UploadError.InvalidUpload,
                            "Received file data before a file header.");
                    }

                    if (activeDeclaredLength is { } declared && activeFileWritten + frame.Data.Length > declared)
                    {
                        throw new UploadRejectedException(
                            UploadError.InvalidUpload,
                            "Received more bytes than the declared file length.");
                    }

                    await activeWriter.WriteAsync(frame.Data, cancellationToken).ConfigureAwait(false);
                    activeFileWritten += frame.Data.Length;
                    totalReceivedBytes += frame.Data.Length;
                    await UploadPipeline.ReportAsync(
                        progress,
                        new UploadProgress(
                            UploadStage.Receiving,
                            activeFileNumber,
                            activeFileWritten,
                            activeDeclaredLength),
                        cancellationToken).ConfigureAwait(false);
                }

                if (frame.EndOfFile)
                {
                    if (activeWriter is null)
                    {
                        throw new UploadRejectedException(
                            UploadError.InvalidUpload,
                            "Received end-of-file marker with no active file.");
                    }

                    await CloseActiveFileAsync(activeWriter, activeFileWritten, activeDeclaredLength)
                        .ConfigureAwait(false);
                    activeWriter = null;
                    activeFileWritten = 0;
                    activeDeclaredLength = null;
                }
            }

            await CloseActiveFileAsync(activeWriter, activeFileWritten, activeDeclaredLength).ConfigureAwait(false);
            activeWriter = null;

            await UploadPipeline.ReportAsync(
                progress,
                new UploadProgress(UploadStage.Receiving, null, totalReceivedBytes, totalReceivedBytes),
                cancellationToken).ConfigureAwait(false);
            return fields.AsReadOnly();
        }
        finally
        {
            if (activeWriter is not null)
            {
                await activeWriter.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task CloseActiveFileAsync(
        Stream? writer,
        long written,
        long? declaredLength)
    {
        if (writer is null)
        {
            return;
        }

        await writer.DisposeAsync().ConfigureAwait(false);
        if (declaredLength is { } expected && written != expected)
        {
            throw new UploadRejectedException(
                UploadError.InvalidUpload,
                "Received byte count did not match the declared file length.");
        }
    }
}
