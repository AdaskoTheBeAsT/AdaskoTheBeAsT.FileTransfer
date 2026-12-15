using System.Buffers;
using System.Text;
using AdaskoTheBeAsT.FileTransfer.DependencyInjection;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.Source.HotChocolate;

internal sealed class HotChocolateUploadExecutor(
    IServiceProvider services,
    HotChocolateUploadOptions? defaults = null) : IHotChocolateUploadExecutor
{
    private const int CopyBufferSize = 64 * 1024;

    public Task<UploadBatchResult> ExecuteAsync(
        IFile file,
        HotChocolateUploadExecutionOptions? options = null,
        IUploadProgress? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        return ExecuteAsync([file], options, progress, cancellationToken);
    }

    public async Task<UploadBatchResult> ExecuteAsync(
        IEnumerable<IFile> files,
        HotChocolateUploadExecutionOptions? options = null,
        IUploadProgress? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(files);

        var pipelineName = options?.PipelineName ?? defaults?.PipelineName ?? FileTransferDefaults.DefaultPipelineName;
        var targetName = options?.TargetName ?? defaults?.TargetName ?? "";
        var fieldName = options?.FieldName ?? "file";
        var configuredLimits = options?.Limits ?? defaults?.Limits ?? new UploadLimits();

        ArgumentException.ThrowIfNullOrWhiteSpace(pipelineName);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetName);
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldName);
        configuredLimits.Validate();

        var pipeline = services.GetRequiredKeyedService<UploadPipeline>(pipelineName);
        var target = services.GetRequiredKeyedService<IUploadStorage>(targetName);

        return await pipeline.RunAsync(
            (
                workspace,
                ct) => ReceiveAsync(files, workspace, fieldName, options?.Fields, progress, ct),
            target,
            configuredLimits,
            progress,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<UploadField>> ReceiveAsync(
        IEnumerable<IFile> files,
        UploadWorkspace workspace,
        string fieldName,
        IReadOnlyList<UploadField>? configuredFields,
        IUploadProgress? progress,
        CancellationToken cancellationToken)
    {
        var validatedFields = ValidateFields(configuredFields, workspace.Limits);
        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        var context = new ReceiveContext(workspace, fieldName, buffer, progress);
        long totalReceivedBytes = 0;
        var fileNumber = 0;

        try
        {
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                fileNumber++;
                totalReceivedBytes += await ReceiveSingleFileAsync(context, file, fileNumber, cancellationToken)
                    .ConfigureAwait(false);
            }

            await UploadPipeline.ReportAsync(
                progress,
                new UploadProgress(UploadStage.Receiving, null, totalReceivedBytes, totalReceivedBytes),
                cancellationToken).ConfigureAwait(false);
            return validatedFields;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task<long> ReceiveSingleFileAsync(
        ReceiveContext context,
        IFile? file,
        int fileNumber,
        CancellationToken cancellationToken)
    {
        if (file is null)
        {
            throw new UploadRejectedException(UploadError.InvalidUpload, "Upload list contains a null file.");
        }

        var declaredLength = ResolveDeclaredLength(file.Length, context.Workspace.Limits.MaxFileBytes);
        var (_, writer) = context.Workspace.CreateFile(
            new IncomingUpload(context.FieldName, file.Name ?? string.Empty));
        long fileWritten;

        await using (writer.ConfigureAwait(false))
        {
            await UploadPipeline.ReportAsync(
                context.Progress,
                new UploadProgress(UploadStage.Receiving, fileNumber, 0, declaredLength),
                cancellationToken).ConfigureAwait(false);

            await using var source = file.OpenReadStream();
            fileWritten = await CopyFileStreamAsync(
                source,
                writer,
                context,
                fileNumber,
                declaredLength,
                cancellationToken).ConfigureAwait(false);
        }

        if (declaredLength is { } expectedLength && fileWritten != expectedLength)
        {
            throw new UploadRejectedException(
                UploadError.InvalidUpload,
                "Received byte count did not match the declared file length.");
        }

        return fileWritten;
    }

    private static async Task<long> CopyFileStreamAsync(
        Stream source,
        Stream writer,
        ReceiveContext context,
        int fileNumber,
        long? declaredLength,
        CancellationToken cancellationToken)
    {
        long fileWritten = 0;
        while (true)
        {
            var read = await source.ReadAsync(context.Buffer.AsMemory(0, CopyBufferSize), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                return fileWritten;
            }

            if (declaredLength is { } expected && fileWritten + read > expected)
            {
                throw new UploadRejectedException(
                    UploadError.InvalidUpload,
                    "Received more bytes than the declared file length.");
            }

            await writer.WriteAsync(context.Buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            fileWritten += read;
            await UploadPipeline.ReportAsync(
                context.Progress,
                new UploadProgress(UploadStage.Receiving, fileNumber, fileWritten, declaredLength),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static long? ResolveDeclaredLength(
        long? fileLength,
        long maxFileBytes)
    {
        if (fileLength is < 0)
        {
            throw new UploadRejectedException(
                UploadError.InvalidUpload,
                "Declared file length must be positive.");
        }

        if (fileLength is > 0 and var declared)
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

    private sealed record ReceiveContext(
        UploadWorkspace Workspace,
        string FieldName,
        byte[] Buffer,
        IUploadProgress? Progress);

    private static IReadOnlyList<UploadField> ValidateFields(
        IReadOnlyList<UploadField>? configuredFields,
        UploadLimits limits)
    {
        if (configuredFields is null || configuredFields.Count == 0)
        {
            return Array.Empty<UploadField>();
        }

        if (configuredFields.Count > limits.MaxFields)
        {
            throw new UploadRejectedException(UploadError.InvalidUpload, "Too many metadata fields.");
        }

        var result = new List<UploadField>(configuredFields.Count);
        foreach (var field in configuredFields)
        {
            if (field is null || string.IsNullOrWhiteSpace(field.Name))
            {
                throw new UploadRejectedException(UploadError.InvalidUpload, "Metadata field name is required.");
            }

            var value = field.Value ?? string.Empty;
            var byteCount = Encoding.UTF8.GetByteCount(field.Name) + Encoding.UTF8.GetByteCount(value);
            if (byteCount > limits.MaxFieldBytes)
            {
                throw new UploadRejectedException(
                    UploadError.TooLarge,
                    "Metadata field exceeds the configured byte limit.");
            }

            result.Add(new UploadField(field.Name, value));
        }

        return result.AsReadOnly();
    }
}
