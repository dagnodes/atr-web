namespace ATR.Web.ServiceModel.Types;

/// <summary>One report's verdict in one of its captures. Does not carry standard error or any host path.</summary>
public sealed class AtrReportSummary
{
    /// <summary>The report identifier: <c>layout</c>, <c>post-upgrade</c>, <c>assets</c>, <c>status</c>, <c>audit</c>.</summary>
    public required string Name { get; set; }

    public required AtrReportKind Kind
    {
        get;
        set => field = value != default && Enum.IsDefined(value)
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "Not a member of AtrReportKind.");
    }

    /// <summary>The id of the report's capture, <c>yyyyMMddTHHmmssZ</c>, which names it together with the report;
    /// absent for <c>notCollected</c>.</summary>
    public string? SnapshotId { get; set; }

    /// <summary>When the capture's command started, UTC; absent when the report has no capture or its record of the
    /// time is lost.</summary>
    public DateTimeOffset? CollectedAt { get; set; }

    /// <summary>The first line of <c>ai-tools-admin --version</c> the run that saved the capture read.</summary>
    public string? AtrVersion { get; set; }

    public int? ExitCode { get; set; }

    public required AtrReportVerdict Verdict
    {
        get;
        set => field = value != default && Enum.IsDefined(value)
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "Not a member of AtrReportVerdict.");
    }

    /// <summary>True when <see cref="CollectedAt"/> is older than the configured staleness limit.</summary>
    public required bool Stale { get; set; }

    /// <summary>Absent for a text report and for <c>notCollected</c>, <c>malformed</c>, <c>usageError</c> and <c>failed</c>.</summary>
    public AtrRecordSeverityCounts? Counts { get; set; }

    /// <summary>Set with <see cref="AtrReportVerdict.Malformed"/>: <c>stream-malformed</c>, <c>stream-too-large</c>,
    /// <c>exit-fold-mismatch</c>, <c>meta-missing</c>, <c>exit-unreadable</c>; and with <see cref="AtrReportVerdict.Failed"/> for a command the collector
    /// ended at its timeout: <c>timed-out</c>.</summary>
    public string? SnapshotErrorCode { get; set; }
}
