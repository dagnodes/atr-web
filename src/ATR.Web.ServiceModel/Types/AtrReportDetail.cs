namespace ATR.Web.ServiceModel.Types;

/// <summary>The <see cref="AtrReportSummary"/> fields of one report, plus what the single-report endpoint alone serves.</summary>
public sealed class AtrReportDetail
{
    public required string Name { get; set; }

    public required AtrReportKind Kind { get; set; }

    /// <summary>The id of the report's capture, <c>yyyyMMddTHHmmssZ</c>; a records page reads it as <c>snapshot</c>.</summary>
    public string? SnapshotId { get; set; }

    public DateTimeOffset? CollectedAt { get; set; }

    public string? AtrVersion { get; set; }

    public int? ExitCode { get; set; }

    public required AtrVerdict Verdict { get; set; }

    public bool Stale { get; set; }

    public AtrSeverityCounts? Counts { get; set; }

    public string? ErrorCode { get; set; }

    /// <summary>The argument vector the collector ran.</summary>
    public string? Command { get; set; }

    /// <summary>The command's standard error, decoded as UTF-8.</summary>
    public string? Stderr { get; set; }

    /// <summary>Standard output of a <see cref="AtrReportKind.Text"/> report, decoded as UTF-8.</summary>
    public string? Text { get; set; }
}
