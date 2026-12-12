using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>
/// OpenTelemetry-compatible <see cref="ActivitySource"/> and <see cref="Meter"/> instrumentation
/// for <c>AdaskoTheBeAsT.FileTransfer</c> upload pipelines, malware scanners, promotions, and quarantine cleanup.
/// </summary>
public static class FileTransferTelemetry
{
    public const string ActivitySourceName = "AdaskoTheBeAsT.FileTransfer";
    public const string MeterName = "AdaskoTheBeAsT.FileTransfer";

    public static readonly ActivitySource ActivitySource = new(ActivitySourceName, "1.0.0");

    public static readonly Meter Meter = new(MeterName, "1.0.0");

    private static readonly Counter<long> UploadsStartedCounter = Meter.CreateCounter<long>(
        "filetransfer.uploads.started",
        unit: "{upload}",
        description: "Total upload pipeline executions started.");

    private static readonly Counter<long> UploadsCompletedCounter = Meter.CreateCounter<long>(
        "filetransfer.uploads.completed",
        unit: "{upload}",
        description: "Total upload pipeline executions finished by outcome.");

    private static readonly Counter<long> UploadedBytesCounter = Meter.CreateCounter<long>(
        "filetransfer.uploads.bytes",
        unit: "By",
        description: "Total validated bytes uploaded across all completed files.");

    private static readonly Histogram<double> UploadDurationHistogram = Meter.CreateHistogram<double>(
        "filetransfer.uploads.duration",
        unit: "ms",
        description: "End-to-end upload pipeline execution duration in milliseconds.");

    private static readonly Counter<long> ScansCompletedCounter = Meter.CreateCounter<long>(
        "filetransfer.scans.completed",
        unit: "{scan}",
        description: "Total malware scans completed by scanner, mode, and verdict.");

    private static readonly Histogram<double> ScanDurationHistogram = Meter.CreateHistogram<double>(
        "filetransfer.scans.duration",
        unit: "ms",
        description: "Individual file malware scan duration in milliseconds.");

    private static readonly Counter<long> PromotionsCompletedCounter = Meter.CreateCounter<long>(
        "filetransfer.promotions.completed",
        unit: "{promotion}",
        description: "Total quarantine-to-destination promotions finished by strategy and outcome.");

    private static readonly Counter<long> QuarantineReapedCounter = Meter.CreateCounter<long>(
        "filetransfer.quarantine.reaped",
        unit: "{job}",
        description: "Total expired quarantine upload jobs reaped.");

    public static Activity? StartUploadActivity(
        string operationName,
        string mode)
    {
        var activity = ActivitySource.StartActivity(operationName, ActivityKind.Internal);
        activity?.SetTag("filetransfer.mode", mode);
        return activity;
    }

    public static void RecordUploadStarted(string mode) =>
        UploadsStartedCounter.Add(1, new KeyValuePair<string, object?>("mode", mode));

    public static void RecordUploadCompleted(
        string mode,
        string outcome,
        double durationMilliseconds,
        long bytes = 0)
    {
        UploadsCompletedCounter.Add(
            1,
            new KeyValuePair<string, object?>("mode", mode),
            new KeyValuePair<string, object?>("outcome", outcome));
        UploadDurationHistogram.Record(
            durationMilliseconds,
            new KeyValuePair<string, object?>("mode", mode),
            new KeyValuePair<string, object?>("outcome", outcome));
        if (bytes > 0)
        {
            UploadedBytesCounter.Add(bytes, new KeyValuePair<string, object?>("mode", mode));
        }
    }

    public static void RecordScan(
        string scannerName,
        string scanMode,
        ScanVerdict verdict,
        double durationMilliseconds)
    {
        var tags = new TagList
        {
            { "scanner", scannerName },
            { "mode", scanMode },
            { "verdict", verdict.ToString() },
        };
        ScansCompletedCounter.Add(1, tags);
        ScanDurationHistogram.Record(durationMilliseconds, tags);
    }

    public static void RecordPromotion(
        string strategy,
        string outcome) =>
        PromotionsCompletedCounter.Add(
            1,
            new KeyValuePair<string, object?>("strategy", strategy),
            new KeyValuePair<string, object?>("outcome", outcome));

    public static void RecordQuarantineReaped(long count = 1)
    {
        if (count > 0)
        {
            QuarantineReapedCounter.Add(count);
        }
    }
}
