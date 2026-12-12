namespace AdaskoTheBeAsT.FileTransfer;

/// <summary>Engine-agnostic malware signature or rule match finding reported by an <see cref="IDetailedUploadScanner"/>.</summary>
public sealed record UploadScanFinding(
    string EngineName,
    string Identifier,
    string? Namespace = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyDictionary<string, string>? Metadata = null);

/// <summary>Per-engine scan outcome captured inside an <see cref="UploadScanResult"/>.</summary>
public sealed record UploadScanEngineOutcome(
    string EngineName,
    ScanVerdict Verdict,
    long ScannedBytes,
    string? EngineVersion = null,
    string? RulesOrDatabaseVersion = null,
    IReadOnlyList<UploadScanFinding>? Findings = null,
    TimeSpan Duration = default,
    string? ErrorMessage = null)
{
    public IReadOnlyList<UploadScanFinding> EffectiveFindings => Findings ?? [];
}

/// <summary>Structured scan verdict and diagnostic findings returned by an <see cref="IDetailedUploadScanner"/>.</summary>
public sealed record UploadScanResult(
    ScanVerdict Verdict,
    string ScannerName,
    long ScannedBytes,
    IReadOnlyList<UploadScanFinding>? Findings = null,
    IReadOnlyList<UploadScanEngineOutcome>? Engines = null,
    string? RulesOrDatabaseVersion = null,
    TimeSpan Duration = default,
    string? ErrorMessage = null)
{
    public IReadOnlyList<UploadScanFinding> EffectiveFindings => Findings ?? [];

    public IReadOnlyList<UploadScanEngineOutcome> EffectiveEngines => Engines ?? [];

    /// <summary>Builds a concise summary string suitable for audit logs or <see cref="UploadJobFile.ScannerDetail"/>.</summary>
    public string? FormatSummary()
    {
        var findings = EffectiveFindings;
        if (findings.Count > 0)
        {
            var labels = new string[findings.Count];
            for (var i = 0; i < findings.Count; i++)
            {
                var finding = findings[i];
                labels[i] = string.IsNullOrWhiteSpace(finding.EngineName)
                    ? finding.Identifier
                    : $"{finding.EngineName}:{finding.Identifier}";
            }

            return string.Join(", ", labels);
        }

        if (!string.IsNullOrWhiteSpace(ErrorMessage))
        {
            return ErrorMessage;
        }

        var engines = EffectiveEngines;
        if (engines.Count > 0)
        {
            var parts = new string[engines.Count];
            for (var i = 0; i < engines.Count; i++)
            {
                var engine = engines[i];
                parts[i] = string.IsNullOrWhiteSpace(engine.RulesOrDatabaseVersion)
                    ? $"{engine.EngineName}={engine.Verdict}"
                    : $"{engine.EngineName}={engine.Verdict} ({engine.RulesOrDatabaseVersion})";
            }

            return string.Join("; ", parts);
        }

        return string.IsNullOrWhiteSpace(ScannerName) ? null : $"{ScannerName}={Verdict}";
    }
}

/// <summary>
/// Optional extension of <see cref="IUploadScanner"/> that returns structured findings, engine metadata,
/// ruleset/signature versions, and scan duration alongside the fail-closed <see cref="ScanVerdict"/>.
/// </summary>
public interface IDetailedUploadScanner : IUploadScanner
{
    /// <summary>Scans exactly <paramref name="length"/> bytes and returns structured scan details. Do not dispose the source.</summary>
    Task<UploadScanResult> ScanDetailedAsync(
        Stream source,
        long length,
        CancellationToken cancellationToken);

    /// <summary>Scans a private staged upload file and returns structured scan details.</summary>
    async Task<UploadScanResult> ScanStagedFileDetailedAsync(
        StagedScanFile file,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        cancellationToken.ThrowIfCancellationRequested();
        await using var stream = new FileStream(
            file.FullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await ScanDetailedAsync(stream, file.Length, cancellationToken).ConfigureAwait(false);
    }
}
