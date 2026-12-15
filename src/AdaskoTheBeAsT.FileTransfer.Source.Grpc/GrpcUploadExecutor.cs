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
        await using var state = new ReceiveState(workspace, progress);

        while (await requestStream.MoveNext(cancellationToken).ConfigureAwait(false))
        {
            var frame = readFrame(requestStream.Current);
            await state.ApplyFrameAsync(frame, cancellationToken).ConfigureAwait(false);
        }

        return await state.CompleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private sealed class ReceiveState(
        UploadWorkspace workspace,
        IUploadProgress? progress) : IAsyncDisposable
    {
        private readonly List<UploadField> _fields = [];
        private Stream? _activeWriter;
        private int _activeFileNumber;
        private long _activeFileWritten;
        private long? _activeDeclaredLength;
        private long _totalReceivedBytes;

        public async Task ApplyFrameAsync(
            GrpcUploadFrame frame,
            CancellationToken cancellationToken)
        {
            if (frame.Field is { } field)
            {
                AppendField(field);
            }

            if (frame.FileStart is { } start)
            {
                await StartFileAsync(start, frame.DeclaredLength, cancellationToken).ConfigureAwait(false);
            }

            if (!frame.Data.IsEmpty)
            {
                await WriteChunkAsync(frame.Data, cancellationToken).ConfigureAwait(false);
            }

            if (frame.EndOfFile)
            {
                await EndFileAsync().ConfigureAwait(false);
            }
        }

        public async Task<IReadOnlyList<UploadField>> CompleteAsync(CancellationToken cancellationToken)
        {
            await CloseActiveFileAsync().ConfigureAwait(false);
            await UploadPipeline.ReportAsync(
                progress,
                new UploadProgress(UploadStage.Receiving, null, _totalReceivedBytes, _totalReceivedBytes),
                cancellationToken).ConfigureAwait(false);
            return _fields.AsReadOnly();
        }

        public async ValueTask DisposeAsync()
        {
            if (_activeWriter is not null)
            {
                var writer = _activeWriter;
                _activeWriter = null;
                await writer.DisposeAsync().ConfigureAwait(false);
            }
        }

        private void AppendField(UploadField field)
        {
            if (_fields.Count >= workspace.Limits.MaxFields)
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

            _fields.Add(field);
        }

        private async Task StartFileAsync(
            IncomingUpload start,
            long? declaredLength,
            CancellationToken cancellationToken)
        {
            await CloseActiveFileAsync().ConfigureAwait(false);
            _activeDeclaredLength = ValidateDeclaredLength(declaredLength, workspace.Limits.MaxFileBytes);

            (_, _activeWriter) = workspace.CreateFile(start);
            _activeFileNumber++;
            _activeFileWritten = 0;
            await UploadPipeline.ReportAsync(
                progress,
                new UploadProgress(UploadStage.Receiving, _activeFileNumber, 0, _activeDeclaredLength),
                cancellationToken).ConfigureAwait(false);
        }

        private async Task WriteChunkAsync(
            ReadOnlyMemory<byte> data,
            CancellationToken cancellationToken)
        {
            if (_activeWriter is null)
            {
                throw new UploadRejectedException(
                    UploadError.InvalidUpload,
                    "Received file data before a file header.");
            }

            if (_activeDeclaredLength is { } declared && _activeFileWritten + data.Length > declared)
            {
                throw new UploadRejectedException(
                    UploadError.InvalidUpload,
                    "Received more bytes than the declared file length.");
            }

            await _activeWriter.WriteAsync(data, cancellationToken).ConfigureAwait(false);
            _activeFileWritten += data.Length;
            _totalReceivedBytes += data.Length;
            await UploadPipeline.ReportAsync(
                progress,
                new UploadProgress(
                    UploadStage.Receiving,
                    _activeFileNumber,
                    _activeFileWritten,
                    _activeDeclaredLength),
                cancellationToken).ConfigureAwait(false);
        }

        private async Task EndFileAsync()
        {
            if (_activeWriter is null)
            {
                throw new UploadRejectedException(
                    UploadError.InvalidUpload,
                    "Received end-of-file marker with no active file.");
            }

            await CloseActiveFileAsync().ConfigureAwait(false);
            _activeFileWritten = 0;
            _activeDeclaredLength = null;
        }

        private async Task CloseActiveFileAsync()
        {
            var writer = _activeWriter;
            if (writer is null)
            {
                return;
            }

            _activeWriter = null;
            await writer.DisposeAsync().ConfigureAwait(false);
            if (_activeDeclaredLength is { } expected && _activeFileWritten != expected)
            {
                throw new UploadRejectedException(
                    UploadError.InvalidUpload,
                    "Received byte count did not match the declared file length.");
            }
        }

        private static long? ValidateDeclaredLength(
            long? declaredLength,
            long maxFileBytes)
        {
            if (declaredLength is < 0)
            {
                throw new UploadRejectedException(
                    UploadError.InvalidUpload,
                    "Declared file length must be positive.");
            }

            if (declaredLength is > 0 and var declared)
            {
                if (declared > maxFileBytes)
                {
                    throw new UploadRejectedException(
                        UploadError.TooLarge,
                        "Declared file length exceeds the maximum allowed file size.");
                }

                return declared;
            }

            return null;
        }
    }
}
