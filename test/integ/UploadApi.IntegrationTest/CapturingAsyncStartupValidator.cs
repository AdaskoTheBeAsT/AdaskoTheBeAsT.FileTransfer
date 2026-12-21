using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Options;

namespace UploadApi.IntegrationTest;

internal sealed class CapturingAsyncStartupValidator : IAsyncStartupValidator
{
    private readonly IAsyncStartupValidator _inner;
    private readonly Action<ExceptionDispatchInfo> _onFailure;

    public CapturingAsyncStartupValidator(
        IAsyncStartupValidator inner,
        Action<ExceptionDispatchInfo> onFailure)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(onFailure);

        _inner = inner;
        _onFailure = onFailure;
    }

    public async Task ValidateAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _inner.ValidateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _onFailure(ExceptionDispatchInfo.Capture(ex));
            throw;
        }
    }
}
