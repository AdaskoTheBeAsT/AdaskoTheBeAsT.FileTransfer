using AdaskoTheBeAsT.FileScan.Contracts;
using FileScanVerdict = AdaskoTheBeAsT.FileScan.Contracts.ScanVerdict;
using FileTransferScanVerdict = AdaskoTheBeAsT.FileTransfer.ScanVerdict;

namespace AdaskoTheBeAsT.FileTransfer.AsyncScan;

/// <summary>Result of evaluating a single <see cref="ScanJobResult"/> against a quarantined <see cref="UploadJobFile"/>.</summary>
public sealed record FileVerdictEvaluation(
    FileTransferScanVerdict? EffectiveVerdict,
    string? Detail,
    IReadOnlyDictionary<string, FileTransferScanVerdict> MergedEngines);

/// <summary>
/// Pure policy evaluating TOCTOU version/length invariants and Topology A/B/C multi-engine quorum rules
/// without side effects or storage/broker I/O.
/// </summary>
public interface IVerdictEvaluator
{
    FileVerdictEvaluation Evaluate(
        UploadJob job,
        UploadJobFile targetFile,
        ScanJobResult result);

    string MapErrorCode(FileTransferScanVerdict verdict);

    string MapErrorMessage(FileTransferScanVerdict verdict);
}

/// <summary>
/// Default fail-closed <see cref="IVerdictEvaluator"/> enforcing TOCTOU version/length pinning and
/// <see cref="UploadJob.ExpectedEngineCount"/> multi-engine quorum precedence (<c>Infected &gt; Incomplete &gt; Unavailable &gt; Clean</c>).
/// </summary>
public sealed class DefaultVerdictEvaluator : IVerdictEvaluator
{
    public static DefaultVerdictEvaluator Instance { get; } = new();

    public FileVerdictEvaluation Evaluate(
        UploadJob job,
        UploadJobFile targetFile,
        ScanJobResult result)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(targetFile);
        ArgumentNullException.ThrowIfNull(result);

        var merged = targetFile.EngineVerdicts is null
            ? new Dictionary<string, FileTransferScanVerdict>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, FileTransferScanVerdict>(
                targetFile.EngineVerdicts,
                StringComparer.OrdinalIgnoreCase);

        if (TryDetectToctouMismatch(targetFile, result, merged) is { } toctouFailure)
        {
            return toctouFailure;
        }

        MergeEngineVerdicts(result, merged);

        var detail = BuildDetail(result);

        // Evaluate strict fail-closed precedence across all accumulated engine verdicts AND top-level verdict.
        var topLevelMapped = MapVerdict(result.Verdict);
        if (topLevelMapped != FileTransferScanVerdict.Clean)
        {
            return new FileVerdictEvaluation(topLevelMapped, detail, merged);
        }

        var worst = FindWorstVerdict(merged.Values);
        if (worst.HasValue && worst.Value != FileTransferScanVerdict.Clean)
        {
            return new FileVerdictEvaluation(worst.Value, detail, merged);
        }

        var requiredEngines = Math.Max(1, job.ExpectedEngineCount);
        var effectiveVerdict = merged.Count >= requiredEngines
            ? FileTransferScanVerdict.Clean
            : (FileTransferScanVerdict?)null;
        return new FileVerdictEvaluation(effectiveVerdict, detail, merged);
    }

    private static FileVerdictEvaluation? TryDetectToctouMismatch(
        UploadJobFile targetFile,
        ScanJobResult result,
        Dictionary<string, FileTransferScanVerdict> merged)
    {
        if (!string.IsNullOrWhiteSpace(targetFile.QuarantineReceipt.Version)
            && !string.IsNullOrWhiteSpace(result.ScannedVersion)
            && !string.Equals(targetFile.QuarantineReceipt.Version, result.ScannedVersion, StringComparison.Ordinal))
        {
            merged["toctou-version"] = FileTransferScanVerdict.Incomplete;
            return new FileVerdictEvaluation(
                FileTransferScanVerdict.Incomplete,
                $"TOCTOU version mismatch: expected '{targetFile.QuarantineReceipt.Version}', scanned '{result.ScannedVersion}'.",
                merged);
        }

        if (result.Verdict == FileScanVerdict.Clean
            && result.ScannedBytes > 0
            && result.ScannedBytes != targetFile.File.Length)
        {
            merged["toctou-length"] = FileTransferScanVerdict.Incomplete;
            return new FileVerdictEvaluation(
                FileTransferScanVerdict.Incomplete,
                $"TOCTOU length mismatch: expected {targetFile.File.Length} bytes, scanned {result.ScannedBytes} bytes.",
                merged);
        }

        return null;
    }

    private static void MergeEngineVerdicts(
        ScanJobResult result,
        Dictionary<string, FileTransferScanVerdict> merged)
    {
        if (result.Engines.Count == 0)
        {
            merged["filescan"] = MapVerdict(result.Verdict);
            return;
        }

        for (var i = 0; i < result.Engines.Count; i++)
        {
            var engine = result.Engines[i];
            var key = string.IsNullOrWhiteSpace(engine.EngineName) ? $"engine-{i}" : engine.EngineName.Trim();
            var mappedEngineVerdict = MapVerdict(engine.Verdict);
            merged[key] = merged.TryGetValue(key, out var existingEngineVerdict)
                ? CombinePrecedence(existingEngineVerdict, mappedEngineVerdict)
                : mappedEngineVerdict;
        }
    }

    private static FileTransferScanVerdict? FindWorstVerdict(IEnumerable<FileTransferScanVerdict> verdicts)
    {
        FileTransferScanVerdict? worst = null;
        foreach (var verdict in verdicts)
        {
            worst = worst.HasValue ? CombinePrecedence(worst.Value, verdict) : verdict;
        }

        return worst;
    }

    public string MapErrorCode(FileTransferScanVerdict verdict) =>
        verdict switch
        {
            FileTransferScanVerdict.Infected => nameof(UploadError.Malware),
            FileTransferScanVerdict.Incomplete => nameof(UploadError.ScanIncomplete),
            _ => nameof(UploadError.ScannerUnavailable),
        };

    public string MapErrorMessage(FileTransferScanVerdict verdict) =>
        verdict switch
        {
            FileTransferScanVerdict.Infected => "The file was rejected by the malware scanner.",
            FileTransferScanVerdict.Incomplete => "The malware scanner could not fully scan the file.",
            _ => "The malware scanner failed to return a verdict.",
        };

    private static FileTransferScanVerdict MapVerdict(FileScanVerdict verdict) =>
        verdict switch
        {
            FileScanVerdict.Clean => FileTransferScanVerdict.Clean,
            FileScanVerdict.Infected => FileTransferScanVerdict.Infected,
            FileScanVerdict.Incomplete => FileTransferScanVerdict.Incomplete,
            _ => FileTransferScanVerdict.Unavailable,
        };

    private static FileTransferScanVerdict CombinePrecedence(
        FileTransferScanVerdict a,
        FileTransferScanVerdict b)
    {
        if (a == FileTransferScanVerdict.Infected || b == FileTransferScanVerdict.Infected)
        {
            return FileTransferScanVerdict.Infected;
        }

        if (a == FileTransferScanVerdict.Incomplete || b == FileTransferScanVerdict.Incomplete)
        {
            return FileTransferScanVerdict.Incomplete;
        }

        if (a == FileTransferScanVerdict.Unavailable || b == FileTransferScanVerdict.Unavailable)
        {
            return FileTransferScanVerdict.Unavailable;
        }

        return FileTransferScanVerdict.Clean;
    }

    private static string? BuildDetail(ScanJobResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            return result.ErrorMessage;
        }

        var summary = result.GetEngineVersionsSummary();
        return string.IsNullOrWhiteSpace(summary) ? null : summary;
    }
}
