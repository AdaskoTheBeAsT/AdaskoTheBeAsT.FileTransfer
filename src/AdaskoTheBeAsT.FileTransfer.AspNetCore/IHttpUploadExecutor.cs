using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore;

/// <summary>Runs a named HTTP upload source, validation pipeline, and storage target against an <see cref="HttpContext"/>.</summary>
public interface IHttpUploadExecutor
{
    /// <summary>Executes the configured source -> pipeline -> target upload flow.</summary>
    Task<UploadBatchResult> ExecuteAsync(
        HttpContext context,
        UploadExecutionOptions options,
        IUploadProgress? progress = null,
        CancellationToken cancellationToken = default);
}

internal sealed class HttpUploadExecutor : IHttpUploadExecutor
{
    public async Task<UploadBatchResult> ExecuteAsync(
        HttpContext context,
        UploadExecutionOptions options,
        IUploadProgress? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.SourceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.TargetName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.PipelineName);
        options.Limits?.Validate();

        var services = context.RequestServices;
        var source = services.GetRequiredKeyedService<IHttpUploadSource>(options.SourceName);
        var pipeline = services.GetRequiredKeyedService<UploadPipeline>(options.PipelineName);
        var target = services.GetRequiredKeyedService<IUploadStorage>(options.TargetName);

        var configured = options.Limits ?? source.DefaultLimits;
        var effective = pipeline.EffectiveLimits(configured);
        source.ConfigureRequest(context, effective);

        var rawProgress = progress ?? TryCreateSignalRProgress(context, services);
        var pipelineProgress = rawProgress is null ? null : source.CreateProgress(context, rawProgress);
        var sourceProgress = pipelineProgress ?? NullUploadProgress.Instance;

        var requestAborted = context.RequestAborted;
        using var linked = cancellationToken.CanBeCanceled && requestAborted.CanBeCanceled &&
                           cancellationToken != requestAborted
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, requestAborted)
            : null;
        var token = linked?.Token ?? (cancellationToken.CanBeCanceled ? cancellationToken : requestAborted);

        return await pipeline.RunAsync(
            (
                workspace,
                ct) => source.ReceiveAsync(context, workspace, sourceProgress, ct),
            target,
            configured,
            pipelineProgress,
            token).ConfigureAwait(false);
    }

    private static IUploadProgress? TryCreateSignalRProgress(
        HttpContext context,
        IServiceProvider services)
    {
        var notifier = services.GetService<IUploadProgressNotifier>();
        if (notifier is null)
        {
            return null;
        }

        if (context.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 } userId)
        {
            return null;
        }

        if (!UploadJobHttpMapper.TryParseUploadId(context, out var id))
        {
            return null;
        }

        return notifier.ForUser(userId, id);
    }
}
