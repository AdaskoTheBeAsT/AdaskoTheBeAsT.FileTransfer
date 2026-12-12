namespace UploadApi.Security;

internal static partial class UploadApiLogMessages
{
    [LoggerMessage(
        EventId = 1001,
        Level = LogLevel.Warning,
        Message = "Rate limit rejected request for endpoint '{Endpoint}', partition '{Partition}', path '{Path}'.")]
    public static partial void LogRateLimitRejected(
        ILogger logger,
        string endpoint,
        string partition,
        string path);

    [LoggerMessage(
        EventId = 1002,
        Level = LogLevel.Error,
        Message = "Unhandled exception processing request for path '{Path}'.")]
    public static partial void LogUnhandledException(
        ILogger logger,
        Exception exception,
        string path);
}
