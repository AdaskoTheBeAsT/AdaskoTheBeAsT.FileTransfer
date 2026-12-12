using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace UploadApi.Extensions;

internal static class HealthProbeExtensions
{
    public static IEndpointRouteBuilder MapUploadApiHealthProbes(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapHealthChecks(
            "/health/live",
            new HealthCheckOptions
            {
                Predicate = static _ => false,
                ResponseWriter = WriteSanitizedHealthResponseAsync,
            }).AllowAnonymous();

        endpoints.MapHealthChecks(
            "/health/ready",
            new HealthCheckOptions
            {
                Predicate = static check => check.Tags.Contains("ready"),
                ResponseWriter = WriteSanitizedHealthResponseAsync,
            }).AllowAnonymous();

        return endpoints;
    }

    private static Task WriteSanitizedHealthResponseAsync(
        HttpContext context,
        HealthReport report)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        var payload = JsonSerializer.Serialize(
            new
            {
                status = report.Status.ToString(),
            });
        return context.Response.WriteAsync(payload, context.RequestAborted);
    }
}

internal sealed class StorageDirectoriesHealthCheck(
    IConfiguration configuration,
    IHostEnvironment environment) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var dataRoot = Path.GetFullPath(
                configuration["Uploads:DataRoot"] ?? "sample-data",
                environment.ContentRootPath);
            Directory.CreateDirectory(Path.Combine(dataRoot, "staging"));
            Directory.CreateDirectory(Path.Combine(dataRoot, "quarantine"));
            Directory.CreateDirectory(Path.Combine(dataRoot, "final"));
            return Task.FromResult(HealthCheckResult.Healthy());
        }
        catch (Exception)
        {
            // Never leak local filesystem paths or exception internals through anonymous health probes.
            return Task.FromResult(HealthCheckResult.Unhealthy("Storage workspace unavailable."));
        }
    }
}
