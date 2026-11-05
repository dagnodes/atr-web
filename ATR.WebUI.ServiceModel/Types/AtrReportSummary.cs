namespace ATR.WebUI.ServiceModel.Types;

/// <summary>One report's verdict in the current snapshot. Does not carry standard error or any host path.</summary>
public sealed class AtrReportSummary
{
    /// <summary>The report identifier: <c>layout</c>, <c>post-upgrade</c>, <c>assets</c>, <c>status</c>, <c>audit</c>.</summary>
    public required string Name { get; set; }

    public required AtrReportKind Kind { get; set; }

    /// <summary>When the run that saved the report started, UTC.</summary>
    public DateTimeOffset? CollectedAt { get; set; }

    public int? ExitCode { get; set; }

    public required AtrVerdict Verdict { get; set; }

    /// <summary>True when <see cref="CollectedAt"/> is older than the configured staleness limit.</summary>
    public bool Stale { get; set; }

    /// <summary>Absent for a text report and for <c>notCollected</c>, <c>malformed</c>, <c>usage</c> and <c>failed</c>.</summary>
    public AtrSeverityCounts? Counts { get; set; }

    /// <summary>Set with <see cref="AtrVerdict.Malformed"/>: <c>stream-malformed</c>, <c>exit-fold-mismatch</c>, <c>meta-missing</c>, <c>exit-unreadable</c>.</summary>
    public string? ErrorCode { get; set; }
}
