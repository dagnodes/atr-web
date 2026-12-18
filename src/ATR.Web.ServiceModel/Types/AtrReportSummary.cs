namespace ATR.Web.ServiceModel.Types;

/// <summary>One report's verdict in one of its captures. Does not carry standard error or any host path.</summary>
public sealed class AtrReportSummary
{
    /// <summary>The report identifier: <c>layout</c>, <c>post-upgrade</c>, <c>assets</c>, <c>status</c>, <c>audit</c>.</summary>
    public required string Name { get; set; }

    public required AtrReportKind Kind { get; set; }

    /// <summary>The id of the report's capture, <c>yyyyMMddTHHmmssZ</c>, which names it together with the report;
    /// absent for <c>notCollected</c>.</summary>
    public string? SnapshotId { get; set; }

    /// <summary>When the capture's command started, UTC; absent when the report has no capture or its record of the
    /// time is lost.</summary>
    public DateTimeOffset? CollectedAt { get; set; }

    /// <summary>The first line of <c>ai-tools-admin --version</c> the run that saved the capture read.</summary>
    public string? AtrVersion { get; set; }

    public int? ExitCode { get; set; }

    public required AtrVerdict Verdict { get; set; }

    /// <summary>True when <see cref="CollectedAt"/> is older than the configured staleness limit.</summary>
    public bool Stale { get; set; }

    /// <summary>Absent for a text report and for <c>notCollected</c>, <c>malformed</c>, <c>usage</c> and <c>failed</c>.</summary>
    public AtrSeverityCounts? Counts { get; set; }

    /// <summary>Set with <see cref="AtrVerdict.Malformed"/>: <c>stream-malformed</c>, <c>exit-fold-mismatch</c>,
    /// <c>meta-missing</c>, <c>exit-unreadable</c>; and with <see cref="AtrVerdict.Failed"/> for a command the collector
    /// ended at its timeout: <c>timed-out</c>.</summary>
    public string? ErrorCode { get; set; }
}
