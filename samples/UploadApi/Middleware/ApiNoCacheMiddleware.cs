using Microsoft.Net.Http.Headers;

namespace UploadApi.Middleware;

/// <summary>
/// Applies <c>Cache-Control: no-store</c>, <c>Pragma: no-cache</c>, and <c>Expires: 0</c>
/// to upload, session, and health responses so private upload receipts or session state are never cached.
/// </summary>
internal sealed class ApiNoCacheMiddleware(RequestDelegate next)
{
    private readonly RequestDelegate _next = next ?? throw new ArgumentNullException(nameof(next));

    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var path = context.Request.Path;
        if (path.StartsWithSegments("/uploads", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/demo", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/auth", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/signin-oidc", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/signout-callback-oidc", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.OnStarting(
                static state =>
                {
                    var httpContext = (HttpContext)state;
                    httpContext.Response.Headers[HeaderNames.CacheControl] = "no-store";
                    httpContext.Response.Headers[HeaderNames.Pragma] = "no-cache";
                    httpContext.Response.Headers[HeaderNames.Expires] = "0";
                    return Task.CompletedTask;
                },
                context);
        }

        return _next(context);
    }
}
