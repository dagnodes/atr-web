using ATR.Web.ServiceInterface.Records;
using ATR.Web.ServiceModel.Types;

namespace ATR.Web.ServiceInterface.Endpoints;

/// <summary>Maps a <see cref="ReportReading"/> to its wire form. Pure: the caller passes the clock reading, once per
/// request, so every report of one response is judged stale against the same moment.</summary>
internal static class ReportMapping
{
    /// <summary>True when the report's capture started longer than <paramref name="staleAfter"/> before
    /// <paramref name="now"/>; a report without a known time is not stale, since its verdict already says it was not
    /// read.</summary>
    public static bool IsStale(DateTimeOffset? collectedAt, DateTimeOffset now, TimeSpan staleAfter) =>
        collectedAt is { } at && now - at > staleAfter;

    /// <summary>The summary, which does not carry standard error, the command or the text.</summary>
    public static AtrReportSummary ToSummary(ReportReading reading, DateTimeOffset now, TimeSpan staleAfter) => new()
    {
        Name = reading.Report.Name,
        Kind = reading.Report.Kind,
        SnapshotId = reading.SnapshotId,
        CollectedAt = reading.CollectedAt,
        AtrVersion = reading.AtrVersion,
        ExitCode = reading.ExitCode,
        Verdict = reading.Outcome.Verdict,
        Stale = IsStale(reading.CollectedAt, now, staleAfter),
        Counts = reading.Outcome.Counts,
        SnapshotErrorCode = reading.Outcome.SnapshotErrorCode,
    };

    public static AtrReportDetail ToDetail(ReportReading reading, DateTimeOffset now, TimeSpan staleAfter) => new()
    {
        Name = reading.Report.Name,
        Kind = reading.Report.Kind,
        SnapshotId = reading.SnapshotId,
        CollectedAt = reading.CollectedAt,
        AtrVersion = reading.AtrVersion,
        ExitCode = reading.ExitCode,
        Verdict = reading.Outcome.Verdict,
        Stale = IsStale(reading.CollectedAt, now, staleAfter),
        Counts = reading.Outcome.Counts,
        SnapshotErrorCode = reading.Outcome.SnapshotErrorCode,
        Command = reading.Command,
        Stderr = reading.Stderr,
        Text = reading.Text,
    };
}
