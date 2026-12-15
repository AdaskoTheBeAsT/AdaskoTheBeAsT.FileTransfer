using System.Net;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using AdaskoTheBeAsT.FileScan.Abstractions;
using AdaskoTheBeAsT.FileScan.Contracts;
using Polly;
using FileScanVerdict = AdaskoTheBeAsT.FileScan.Contracts.ScanVerdict;
using TransferScanVerdict = AdaskoTheBeAsT.FileTransfer.ScanVerdict;

namespace AdaskoTheBeAsT.FileTransfer.Scanner.FileScan;

internal static class FileScanVerdictMapper
{
    private const string HttpScannerName = "FileScan.Http";
    private const string EngineScannerName = "FileScan.Engine";

    public static ScanEngineOptions? CloneScanOptions(ScanEngineOptions? source) =>
        source is null ? null : source with { };

    public static TransferScanVerdict MapVerdict(FileScanVerdict verdict) => verdict switch
    {
        FileScanVerdict.Clean => TransferScanVerdict.Clean,
        FileScanVerdict.Infected => TransferScanVerdict.Infected,
        FileScanVerdict.Incomplete => TransferScanVerdict.Incomplete,
        FileScanVerdict.Failed => TransferScanVerdict.Unavailable,
        _ => TransferScanVerdict.Unavailable,
    };

    public static TransferScanVerdict MapStreamVerdict(
        ScanResponse? result,
        long expectedLength)
    {
        if (result is null)
        {
            return TransferScanVerdict.Unavailable;
        }

        return result.Verdict switch
        {
            FileScanVerdict.Infected => TransferScanVerdict.Infected,
            FileScanVerdict.Incomplete => TransferScanVerdict.Incomplete,
            FileScanVerdict.Failed => TransferScanVerdict.Unavailable,
            FileScanVerdict.Clean => result.ScannedBytes == expectedLength
                ? TransferScanVerdict.Clean
                : TransferScanVerdict.Incomplete,
            _ => TransferScanVerdict.Unavailable,
        };
    }

    public static UploadScanResult MapStreamDetailedResult(
        ScanResponse? result,
        long expectedLength,
        TimeSpan elapsed)
    {
        var verdict = MapStreamVerdict(result, expectedLength);
        if (result is null)
        {
            return new UploadScanResult(
                verdict,
                HttpScannerName,
                0,
                Duration: elapsed,
                ErrorMessage: "FileScan service returned an empty scan response.");
        }

        var (engines, findings, rulesVersion) = MapEnginesAndFindings(result.Engines);
        var errorMessage = result.ErrorMessage;
        if (string.IsNullOrWhiteSpace(errorMessage)
            && result.Verdict == FileScanVerdict.Clean
            && result.ScannedBytes != expectedLength)
        {
            errorMessage =
                $"Scanned byte count ({result.ScannedBytes}) did not match expected length ({expectedLength}).";
        }

        var duration = result.DurationMilliseconds > 0
            ? TimeSpan.FromMilliseconds(result.DurationMilliseconds)
            : elapsed;

        return new UploadScanResult(
            verdict,
            HttpScannerName,
            result.ScannedBytes,
            Findings: findings.Count > 0 ? findings : null,
            Engines: engines.Count > 0 ? engines : null,
            RulesOrDatabaseVersion: rulesVersion,
            Duration: duration,
            ErrorMessage: errorMessage);
    }

    public static TransferScanVerdict MapEngineVerdict(
        ScanEngineResult? result,
        long expectedLength)
    {
        if (result is null)
        {
            return TransferScanVerdict.Unavailable;
        }

        return result.Verdict switch
        {
            FileScanVerdict.Infected => TransferScanVerdict.Infected,
            FileScanVerdict.Incomplete => TransferScanVerdict.Incomplete,
            FileScanVerdict.Failed => TransferScanVerdict.Unavailable,
            FileScanVerdict.Clean => result.ScannedBytes == expectedLength
                ? TransferScanVerdict.Clean
                : TransferScanVerdict.Incomplete,
            _ => TransferScanVerdict.Unavailable,
        };
    }

    public static UploadScanResult MapEngineDetailedResult(
        ScanEngineResult? result,
        long expectedLength,
        TimeSpan elapsed)
    {
        var verdict = MapEngineVerdict(result, expectedLength);
        if (result is null)
        {
            return new UploadScanResult(
                verdict,
                EngineScannerName,
                0,
                Duration: elapsed,
                ErrorMessage: "Scan engine returned a null result.");
        }

        var (engines, findings, rulesVersion) = MapEnginesAndFindings([result]);
        var errorMessage = result.ErrorMessage;
        if (string.IsNullOrWhiteSpace(errorMessage)
            && result.Verdict == FileScanVerdict.Clean
            && result.ScannedBytes != expectedLength)
        {
            errorMessage =
                $"Scanned byte count ({result.ScannedBytes}) did not match expected length ({expectedLength}).";
        }

        var duration = result.Duration > TimeSpan.Zero ? result.Duration : elapsed;

        return new UploadScanResult(
            verdict,
            string.IsNullOrWhiteSpace(result.EngineName) ? EngineScannerName : result.EngineName,
            result.ScannedBytes,
            Findings: findings.Count > 0 ? findings : null,
            Engines: engines.Count > 0 ? engines : null,
            RulesOrDatabaseVersion: rulesVersion ?? result.RulesOrDatabaseVersion,
            Duration: duration,
            ErrorMessage: errorMessage);
    }

    public static TransferScanVerdict MapReferenceVerdict(
        ReferenceScanResult? result,
        string? expectedVersion,
        long? expectedLength)
    {
        if (result is null)
        {
            return TransferScanVerdict.Unavailable;
        }

        if (result.Verdict == FileScanVerdict.Infected)
        {
            return TransferScanVerdict.Infected;
        }

        if (result.Verdict == FileScanVerdict.Incomplete)
        {
            return TransferScanVerdict.Incomplete;
        }

        if (result.Verdict != FileScanVerdict.Clean)
        {
            return TransferScanVerdict.Unavailable;
        }

        if (expectedLength.HasValue && result.ScannedBytes != expectedLength.Value)
        {
            return TransferScanVerdict.Incomplete;
        }

        if (!string.IsNullOrWhiteSpace(expectedVersion)
            && !string.Equals(result.ScannedVersion, expectedVersion.Trim(), StringComparison.Ordinal))
        {
            return TransferScanVerdict.Incomplete;
        }

        return TransferScanVerdict.Clean;
    }

    public static UploadScanResult MapReferenceDetailedResult(
        ReferenceScanResult? result,
        string? expectedVersion,
        long? expectedLength,
        TimeSpan elapsed)
    {
        var verdict = MapReferenceVerdict(result, expectedVersion, expectedLength);
        if (result is null)
        {
            return new UploadScanResult(
                verdict,
                HttpScannerName,
                0,
                Duration: elapsed,
                ErrorMessage: "FileScan reference scan returned an empty response.");
        }

        var (engines, findings, rulesVersion) = MapEnginesAndFindings(result.Engines);
        var errorMessage = result.ErrorMessage;
        if (string.IsNullOrWhiteSpace(errorMessage) && result.Verdict == FileScanVerdict.Clean)
        {
            if (expectedLength.HasValue && result.ScannedBytes != expectedLength.Value)
            {
                errorMessage =
                    $"Reference scan length ({result.ScannedBytes}) did not match expected length ({expectedLength.Value}).";
            }
            else if (!string.IsNullOrWhiteSpace(expectedVersion)
                     && !string.Equals(result.ScannedVersion, expectedVersion.Trim(), StringComparison.Ordinal))
            {
                errorMessage =
                    $"Reference scan version '{result.ScannedVersion}' did not match expected version '{expectedVersion.Trim()}'.";
            }
        }

        return new UploadScanResult(
            verdict,
            HttpScannerName,
            result.ScannedBytes,
            Findings: findings.Count > 0 ? findings : null,
            Engines: engines.Count > 0 ? engines : null,
            RulesOrDatabaseVersion: rulesVersion,
            Duration: elapsed,
            ErrorMessage: errorMessage);
    }

    public static UploadScanResult CreateExceptionDetailedResult(
        string scannerName,
        TransferScanVerdict verdict,
        Exception error,
        TimeSpan elapsed) =>
        new(
            verdict,
            scannerName,
            0,
            Duration: elapsed,
            ErrorMessage: error.Message);

    public static TransferScanVerdict MapTransportException(
        Exception error,
        CancellationToken callerToken)
    {
        if (error is InvalidDataException)
        {
            return TransferScanVerdict.Incomplete;
        }

        if (error is HttpRequestException httpError)
        {
            callerToken.ThrowIfCancellationRequested();
            if (HasInnerException<InvalidDataException>(httpError)
                || httpError.StatusCode == HttpStatusCode.RequestEntityTooLarge)
            {
                return TransferScanVerdict.Incomplete;
            }

            return TransferScanVerdict.Unavailable;
        }

        if (error is OperationCanceledException)
        {
            callerToken.ThrowIfCancellationRequested();
            return TransferScanVerdict.Unavailable;
        }

        if (error is IOException or TimeoutException or JsonException or ExecutionRejectedException
            or InvalidOperationException)
        {
            callerToken.ThrowIfCancellationRequested();
            if (HasInnerException<InvalidDataException>(error))
            {
                return TransferScanVerdict.Incomplete;
            }

            return TransferScanVerdict.Unavailable;
        }

        ExceptionDispatchInfo.Capture(error).Throw();
        return TransferScanVerdict.Unavailable;
    }

    public static TransferScanVerdict MapEngineException(
        Exception error,
        CancellationToken callerToken)
    {
        if (error is FileScanPayloadTooLargeException)
        {
            return TransferScanVerdict.Incomplete;
        }

        if (error is FileScanException)
        {
            callerToken.ThrowIfCancellationRequested();
            return TransferScanVerdict.Unavailable;
        }

        return MapTransportException(error, callerToken);
    }

    private static (List<UploadScanEngineOutcome> Engines, List<UploadScanFinding> Findings, string? RulesVersion)
        MapEnginesAndFindings(IReadOnlyList<ScanEngineResult>? sourceEngines)
    {
        var engines = new List<UploadScanEngineOutcome>();
        var findings = new List<UploadScanFinding>();
        string? rulesVersion = null;

        if (sourceEngines is null || sourceEngines.Count == 0)
        {
            return (engines, findings, rulesVersion);
        }

        for (var i = 0; i < sourceEngines.Count; i++)
        {
            CollectEngineOutcome(sourceEngines[i], engines, findings, ref rulesVersion);
        }

        return (engines, findings, rulesVersion);
    }

    private static void CollectEngineOutcome(
        ScanEngineResult engine,
        List<UploadScanEngineOutcome> engines,
        List<UploadScanFinding> findings,
        ref string? rulesVersion)
    {
        if (engine.SubResults is { Count: > 0 } subResults)
        {
            for (var i = 0; i < subResults.Count; i++)
            {
                CollectEngineOutcome(subResults[i], engines, findings, ref rulesVersion);
            }

            return;
        }

        List<UploadScanFinding>? engineFindings = null;
        if (engine.Findings is { Count: > 0 } sourceFindings)
        {
            engineFindings = new List<UploadScanFinding>(sourceFindings.Count);
            for (var i = 0; i < sourceFindings.Count; i++)
            {
                var sourceFinding = sourceFindings[i];
                var mapped = new UploadScanFinding(
                    string.IsNullOrWhiteSpace(sourceFinding.EngineName) ? engine.EngineName : sourceFinding.EngineName,
                    sourceFinding.Identifier,
                    sourceFinding.Namespace,
                    sourceFinding.Tags,
                    sourceFinding.Metadata);
                engineFindings.Add(mapped);
                findings.Add(mapped);
            }
        }

        if (rulesVersion is null && !string.IsNullOrWhiteSpace(engine.RulesOrDatabaseVersion))
        {
            rulesVersion = engine.RulesOrDatabaseVersion;
        }

        engines.Add(
            new UploadScanEngineOutcome(
                engine.EngineName,
                MapVerdict(engine.Verdict),
                engine.ScannedBytes,
                engine.EngineVersion,
                engine.RulesOrDatabaseVersion,
                engineFindings,
                engine.Duration,
                engine.ErrorMessage));
    }

    private static bool HasInnerException<TException>(Exception error)
        where TException : Exception
    {
        for (var current = error.InnerException; current is not null; current = current.InnerException)
        {
            if (current is TException)
            {
                return true;
            }
        }

        return false;
    }
}
