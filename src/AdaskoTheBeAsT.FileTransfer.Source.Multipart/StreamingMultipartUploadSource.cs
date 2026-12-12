using AdaskoTheBeAsT.FileTransfer.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace AdaskoTheBeAsT.FileTransfer.Source.Multipart;

/// <summary>Options for configuring <see cref="StreamingMultipartUploadSource"/>.</summary>
public sealed class StreamingMultipartUploadSourceOptions
{
    /// <summary>Default upload limits applied when the route does not specify custom limits. Defaults to <see cref="UploadLimits"/>.</summary>
    public UploadLimits? DefaultLimits { get; set; }

    /// <summary>Allows streaming clients to send <c>X-Upload-Manifest: 1</c> with a leading <c>__uploadFileSizes</c> field.</summary>
    public bool AllowFileSizeManifest { get; set; } = true;
}

/// <summary>Streams <c>multipart/form-data</c> requests directly into private staging using <see cref="MultipartUploadReader"/>.</summary>
public sealed class StreamingMultipartUploadSource : IHttpUploadSource
{
    private readonly MultipartUploadReader _reader;
    private readonly bool _allowFileSizeManifest;

    public StreamingMultipartUploadSource(StreamingMultipartUploadSourceOptions? options = null)
        : this(new MultipartUploadReader(), options)
    {
    }

    public StreamingMultipartUploadSource(
        MultipartUploadReader reader,
        StreamingMultipartUploadSourceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var limits = options?.DefaultLimits ?? new UploadLimits();
        limits.Validate();
        _reader = reader;
        _allowFileSizeManifest = options?.AllowFileSizeManifest ?? true;
        DefaultLimits = limits;
    }

    /// <inheritdoc />
    public UploadLimits DefaultLimits { get; }

    /// <inheritdoc />
    public void ConfigureRequest(
        HttpContext context,
        UploadLimits effectiveLimits)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(effectiveLimits);

        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
        {
            feature.MaxRequestBodySize = effectiveLimits.MaxRequestBytes;
        }
    }

    /// <inheritdoc />
    public IUploadProgress CreateProgress(
        HttpContext context,
        IUploadProgress progress)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(progress);
        var useManifest = UseManifest(context.Request);
        return new UploadRequestProgress(progress, useManifest ? null : context.Request.ContentLength);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<UploadField>> ReceiveAsync(
        HttpContext context,
        UploadWorkspace workspace,
        IUploadProgress progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(progress);

        var request = context.Request;
        var useManifest = UseManifest(request);
        if (useManifest)
        {
            return await ReadMultipartAsync(
                    request,
                    workspace,
                    new MultipartProgress(progress, useManifest: true),
                    true,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        var original = request.Body;
        using var body = new ReceivingStream(original, request.ContentLength, progress);
        request.Body = body;
        try
        {
            var fields = await ReadMultipartAsync(
                    request,
                    workspace,
                    new MultipartProgress(progress, useManifest: false),
                    false,
                    cancellationToken)
                .ConfigureAwait(false);
            await body.CompleteAsync(cancellationToken).ConfigureAwait(false);
            return fields;
        }
        finally
        {
            request.Body = original;
        }
    }

    private bool UseManifest(HttpRequest request) =>
        _allowFileSizeManifest
        && request.Headers["X-Upload-Manifest"] is { Count: 1 } manifest
        && manifest[0] == "1";

    private async Task<IReadOnlyList<UploadField>> ReadMultipartAsync(
        HttpRequest request,
        UploadWorkspace workspace,
        IMultipartUploadProgress progress,
        bool useManifest,
        CancellationToken token)
    {
        var limits = workspace.Limits;
        try
        {
            var result = await _reader.ReadAsync(
                request,
                new WorkspaceStorage(workspace),
                new MultipartUploadOptions
                {
                    MaxRequestBytes = limits.MaxRequestBytes,
                    MaxFileBytes = limits.MaxFileBytes,
                    MaxFiles = limits.MaxFiles,
                    MaxFields = limits.MaxFields,
                    MaxFieldBytes = limits.MaxFieldBytes,
                    RequireFileSizeManifest = useManifest,
                },
                progress,
                token).ConfigureAwait(false);
            return Array.AsReadOnly(result.Fields.Select(f => new UploadField(f.Name, f.Value)).ToArray());
        }
        catch (MultipartUploadException error)
        {
            var kind = error.Error switch
            {
                MultipartUploadError.UnsupportedMediaType => UploadError.UnsupportedMediaType,
                MultipartUploadError.InvalidMultipart => UploadError.InvalidUpload,
                _ => UploadError.TooLarge,
            };
            throw new UploadRejectedException(kind, error.Message, error);
        }
    }

    private sealed class WorkspaceStorage(UploadWorkspace workspace) : IMultipartUploadStorage
    {
        public ValueTask<MultipartUploadDestination> CreateAsync(
            MultipartFileMetadata metadata,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (key, stream) = workspace.CreateFile(new IncomingUpload(metadata.FieldName, metadata.FileName));
            return ValueTask.FromResult(new MultipartUploadDestination(key, stream));
        }

        // The enclosing pipeline owns the workspace and always cleans it up as a batch.
        public ValueTask DeleteAsync(
            string storageKey,
            CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class MultipartProgress(
        IUploadProgress sink,
        bool useManifest) : IMultipartUploadFileProgress
    {
        public ValueTask ReportAsync(
            MultipartUploadProgress progress,
            CancellationToken cancellationToken) =>
            !useManifest || (progress.Stage == MultipartUploadStage.Transferring &&
                             progress.TotalFileBytesWritten >= progress.DeclaredFileBytes)
                ? ValueTask.CompletedTask
                : UploadPipeline.ReportAsync(
                    sink,
                    new(
                        UploadStage.Receiving,
                        progress.FileNumber,
                        progress.TotalFileBytesWritten,
                        progress.DeclaredFileBytes),
                    cancellationToken);

        public ValueTask ReportFileAsync(
            MultipartFileProgress progress,
            CancellationToken cancellationToken) =>
            UploadPipeline.ReportFileAsync(
                sink,
                new(
                    progress.FileNumber,
                    UploadStage.Receiving,
                    progress.Completed ? UploadFileStageStatus.Completed : UploadFileStageStatus.InProgress,
                    progress.BytesWritten,
                    progress.TotalBytes),
                cancellationToken);
    }
}
