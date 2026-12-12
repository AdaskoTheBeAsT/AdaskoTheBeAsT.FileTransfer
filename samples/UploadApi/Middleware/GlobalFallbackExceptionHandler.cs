using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using UploadApi.Security;

namespace UploadApi.Middleware;

/// <summary>
/// Final catch-all <see cref="IExceptionHandler"/> returning a sanitized RFC 9457 500 response
/// so unhandled exceptions never disclose stack traces, file paths, or internal library details.
/// </summary>
internal sealed class GlobalFallbackExceptionHandler(
    ILogger<GlobalFallbackExceptionHandler>? logger = null,
    IProblemDetailsService? problemDetailsService = null)
    : IExceptionHandler
{
    private readonly ILogger<GlobalFallbackExceptionHandler> _logger =
        logger ?? NullLogger<GlobalFallbackExceptionHandler>.Instance;

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(exception);

        if (httpContext.Response.HasStarted)
        {
            return false;
        }

        UploadApiLogMessages.LogUnhandledException(
            _logger,
            exception,
            LogEntrySanitizer.Sanitize(httpContext.Request.Path.Value));

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        if (problemDetailsService is not null)
        {
            var written = await problemDetailsService.TryWriteAsync(
                    new ProblemDetailsContext
                    {
                        HttpContext = httpContext,
                        ProblemDetails = new ProblemDetails
                        {
                            Status = StatusCodes.Status500InternalServerError,
                            Title = "An unexpected error occurred.",
                            Detail = "An internal error prevented the request from completing.",
                        },
                    })
                .ConfigureAwait(false);
            if (written)
            {
                return true;
            }
        }

        await TypedResults.Problem(
                detail: "An internal error prevented the request from completing.",
                statusCode: StatusCodes.Status500InternalServerError,
                title: "An unexpected error occurred.")
            .ExecuteAsync(httpContext)
            .ConfigureAwait(false);
        return true;
    }
}
