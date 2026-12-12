using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

/// <summary>Options for configuring <see cref="BufferedFormUploadSource"/>.</summary>
public sealed class BufferedFormUploadSourceOptions
{
    /// <summary>Default upload limits applied when the route does not specify custom limits. Defaults to <see cref="UploadLimits.Buffered"/>.</summary>
    public UploadLimits? DefaultLimits { get; set; }
}

/// <summary>Ingests <c>multipart/form-data</c> requests using ASP.NET Core's buffered <see cref="IFormFile"/> form parser.</summary>
public sealed class BufferedFormUploadSource : IHttpUploadSource
{
    public BufferedFormUploadSource(BufferedFormUploadSourceOptions? options = null)
    {
        var limits = options?.DefaultLimits ?? UploadLimits.Buffered;
        limits.Validate();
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
        else
        {
            // The buffered parser depends on an enforced whole-body cap, even without Content-Length.
            throw new InvalidOperationException("The buffered upload source requires a writable server body limit.");
        }
    }

    /// <inheritdoc />
    public IUploadProgress CreateProgress(
        HttpContext context,
        IUploadProgress progress)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(progress);
        return new UploadRequestProgress(progress, context.Request.ContentLength);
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
        var original = request.Body;
        using var body = new ReceivingStream(original, request.ContentLength, progress);
        request.Body = body;
        try
        {
            var fields = await ReadFormIntoWorkspaceAsync(request, workspace, progress, cancellationToken)
                .ConfigureAwait(false);
            await body.CompleteAsync(cancellationToken).ConfigureAwait(false);
            return fields;
        }
        finally
        {
            request.Body = original;
        }
    }

    private static async Task<IReadOnlyList<UploadField>> ReadFormIntoWorkspaceAsync(
        HttpRequest request,
        UploadWorkspace workspace,
        IUploadProgress progress,
        CancellationToken token)
    {
        var limits = workspace.Limits;
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type)
            || !type.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            throw new UploadRejectedException(UploadError.UnsupportedMediaType, "Expected multipart/form-data.");
        }

        if (request.ContentLength > limits.MaxRequestBytes)
        {
            throw new UploadRejectedException(UploadError.TooLarge, "The request is too large.");
        }

        request.HttpContext.Features.Set<IFormFeature>(
            new FormFeature(
                request,
                new FormOptions
                {
                    MultipartBodyLengthLimit = limits.MaxFileBytes,
                    ValueCountLimit = (int)Math.Min(int.MaxValue, (long)limits.MaxFiles + limits.MaxFields),
                }));

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(token).ConfigureAwait(false);
        }
        catch (InvalidDataException error)
        {
            throw new UploadRejectedException(
                UploadError.InvalidUpload,
                "The form is malformed or exceeds its parsing limits.",
                error);
        }

        if (form.Files.Count > limits.MaxFiles)
        {
            throw new UploadRejectedException(UploadError.TooLarge, "Too many files.");
        }

        var fields = new List<UploadField>();
        foreach (var (name, values) in form)
        {
            foreach (var value in values)
            {
                if (fields.Count >= limits.MaxFields || Encoding.UTF8.GetByteCount(value ?? "") > limits.MaxFieldBytes)
                {
                    throw new UploadRejectedException(
                        UploadError.TooLarge,
                        "Form fields exceed the configured limits.");
                }

                fields.Add(new UploadField(name, value ?? ""));
            }
        }

        for (var i = 0; i < form.Files.Count; i++)
        {
            var file = form.Files[i];
            var (_, output) = workspace.CreateFile(new IncomingUpload(file.Name, file.FileName));
            await using (output.ConfigureAwait(false))
            {
                await file.CopyToAsync(output, token).ConfigureAwait(false);
            }

            await UploadPipeline.ReportFileAsync(
                    progress,
                    new(i + 1, UploadStage.Receiving, UploadFileStageStatus.Completed, file.Length, file.Length),
                    token)
                .ConfigureAwait(false);
        }

        return fields.AsReadOnly();
    }
}
