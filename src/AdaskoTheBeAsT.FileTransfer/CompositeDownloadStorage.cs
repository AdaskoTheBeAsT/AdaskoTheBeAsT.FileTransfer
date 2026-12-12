namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Named download target participating in a <see cref="CompositeDownloadStorage"/>.</summary>
public sealed record DownloadStorageTarget(
    string Name,
    IDownloadStorage Storage);

/// <summary>Describes a failover event when a download target failed and the composite moved to the next target.</summary>
public sealed record DownloadTargetFailover(
    string TargetName,
    DownloadRequest Request,
    Exception Exception);

/// <summary>Options for <see cref="CompositeDownloadStorage"/>.</summary>
public sealed class CompositeDownloadStorageOptions
{
    /// <summary>Default categorized errors that trigger failover to the next configured target.</summary>
    public static IReadOnlySet<DownloadError> DefaultFailoverErrors { get; } =
        new HashSet<DownloadError>([DownloadError.Unavailable, DownloadError.NotFound]);

    /// <summary>
    /// Categorized <see cref="DownloadError"/> values that trigger failover to the next target.
    /// Defaults to <see cref="DownloadError.Unavailable"/> and <see cref="DownloadError.NotFound"/>.
    /// </summary>
    public IReadOnlySet<DownloadError> FailoverErrors { get; init; } = DefaultFailoverErrors;

    /// <summary>
    /// Whether unexpected (non-<see cref="DownloadFailedException"/>, non-cancellation) exceptions from a target
    /// also trigger failover to the next target. Defaults to <see langword="true"/>.
    /// </summary>
    public bool FailoverOnUnexpectedException { get; init; } = true;

    /// <summary>Optional callback invoked when a target fails and failover attempts the next target.</summary>
    public Action<DownloadTargetFailover>? OnFailover { get; init; }
}

/// <summary>
/// Streams downloads across multiple named <see cref="IDownloadStorage"/> targets with ordered failover.
/// Resolves per-target receipts when supplied on <see cref="DownloadRequest.Targets"/>.
/// </summary>
public sealed class CompositeDownloadStorage : IDownloadStorage
{
    private readonly DownloadStorageTarget[] _targets;
    private readonly HashSet<DownloadError> _failoverErrors;
    private readonly bool _failoverOnUnexpectedException;
    private readonly Action<DownloadTargetFailover>? _onFailover;

    public CompositeDownloadStorage(
        IEnumerable<DownloadStorageTarget> targets,
        CompositeDownloadStorageOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var list = targets as DownloadStorageTarget[] ?? [.. targets];
        if (list.Length == 0)
        {
            throw new ArgumentException("Configure at least one download storage target.", nameof(targets));
        }

        var seenNames = new HashSet<string>(list.Length, StringComparer.Ordinal);
        for (var i = 0; i < list.Length; i++)
        {
            var entry = list[i] ?? throw new ArgumentException(
                "Configured download targets cannot contain null entries.",
                nameof(targets));
            ArgumentException.ThrowIfNullOrWhiteSpace(entry.Name);
            ArgumentNullException.ThrowIfNull(entry.Storage);
            if (!seenNames.Add(entry.Name))
            {
                throw new ArgumentException($"Duplicate download target name '{entry.Name}'.", nameof(targets));
            }
        }

        var effectiveOptions = options ?? new CompositeDownloadStorageOptions();
        ArgumentNullException.ThrowIfNull(effectiveOptions.FailoverErrors);
        foreach (var error in effectiveOptions.FailoverErrors)
        {
            if (!Enum.IsDefined(error))
            {
                throw new ArgumentOutOfRangeException(nameof(options), "Unsupported download error in FailoverErrors.");
            }
        }

        _targets = list;
        _failoverErrors = [.. effectiveOptions.FailoverErrors];
        _failoverOnUnexpectedException = effectiveOptions.FailoverOnUnexpectedException;
        _onFailover = effectiveOptions.OnFailover;
    }

    public IReadOnlyList<DownloadStorageTarget> Targets => _targets;

    /// <inheritdoc />
    public async Task<DownloadResult> OpenReadAsync(
        DownloadRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        List<Exception>? failures = null;

        for (var i = 0; i < _targets.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = _targets[i];
            if (!TryBuildTargetRequest(request, target.Name, out var effectiveRequest))
            {
                continue;
            }

            try
            {
                var result = await target.Storage.OpenReadAsync(effectiveRequest, cancellationToken)
                    .ConfigureAwait(false);
                result.TargetName = target.Name;
                return result;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ShouldFailover(ex))
            {
                (failures ??= []).Add(ex);
                if (i < _targets.Length - 1)
                {
                    NotifyFailover(target.Name, effectiveRequest, ex);
                }
            }
        }

        if (failures is null || failures.Count == 0)
        {
            throw new DownloadFailedException(
                DownloadError.NotFound,
                "No configured download target contains a confirmed copy of the requested file.");
        }

        if (failures.Count == 1)
        {
            throw failures[0];
        }

        var allNotFound = true;
        for (var i = 0; i < failures.Count; i++)
        {
            if (failures[i] is not DownloadFailedException { Error: DownloadError.NotFound })
            {
                allNotFound = false;
                break;
            }
        }

        throw new DownloadFailedException(
            allNotFound ? DownloadError.NotFound : DownloadError.Unavailable,
            allNotFound
                ? "The requested file was not found in any configured download target."
                : "All configured download targets failed to serve the requested file.",
            new AggregateException("All configured download targets failed.", failures));
    }

    private static bool TryBuildTargetRequest(
        DownloadRequest request,
        string targetName,
        out DownloadRequest effectiveRequest)
    {
        if (request.Targets is { Count: > 0 } targetReceipts)
        {
            for (var i = 0; i < targetReceipts.Count; i++)
            {
                var entry = targetReceipts[i];
                if (string.Equals(entry.TargetName, targetName, StringComparison.Ordinal))
                {
                    if (!entry.Succeeded || entry.Receipt is null)
                    {
                        effectiveRequest = request;
                        return false;
                    }

                    effectiveRequest = new DownloadRequest(
                        entry.Receipt.Id,
                        request.Range,
                        request.MatchTargetVersion ? entry.Receipt.Version : request.IfMatch);
                    return true;
                }
            }
        }

        effectiveRequest = new DownloadRequest(request.Id, request.Range, request.IfMatch);
        return true;
    }

    private bool ShouldFailover(Exception exception) =>
        exception is DownloadFailedException downloadFailed
            ? _failoverErrors.Contains(downloadFailed.Error)
            : _failoverOnUnexpectedException;

    private void NotifyFailover(
        string targetName,
        DownloadRequest request,
        Exception exception)
    {
        if (_onFailover is null)
        {
            return;
        }

        try
        {
            _onFailover(new DownloadTargetFailover(targetName, request, exception));
        }
        catch (Exception)
        {
            // Telemetry callbacks must not disrupt download failover.
        }
    }
}
