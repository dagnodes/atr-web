using ATR.WebUI.ServiceInterface.Records;
using ATR.WebUI.ServiceModel.Types;

namespace ATR.WebUI.ServiceInterface.Endpoints;

/// <summary>Maps a <see cref="ReportReading"/> to its wire form. Pure: the caller passes the clock reading, once per
/// request, so every report of one response is judged stale against the same moment.</summary>
internal static class ReportMapping
{
    /// <summary>True when the run started longer than <paramref name="staleAfter"/> before <paramref name="now"/>;
    /// a report without a run time is not stale, since its verdict already says it was not read.</summary>
    public static bool IsStale(DateTimeOffset? collectedAt, DateTimeOffset now, TimeSpan staleAfter) =>
        collectedAt is { } at && now - at > staleAfter;

    /// <summary>The summary, which does not carry standard error, the command or the text.</summary>
    public static AtrReportSummary ToSummary(ReportReading reading, DateTimeOffset now, TimeSpan staleAfter) => new()
    {
        Name = reading.Report.Name,
        Kind = reading.Report.Kind,
        CollectedAt = reading.CollectedAt,
        ExitCode = reading.ExitCode,
        Verdict = reading.Outcome.Verdict,
        Stale = IsStale(reading.CollectedAt, now, staleAfter),
        Counts = reading.Outcome.Counts,
        ErrorCode = reading.Outcome.ErrorCode,
    };

    public static AtrReportDetail ToDetail(ReportReading reading, string? snapshotId, DateTimeOffset now,
        TimeSpan staleAfter) => new()
        {
            Name = reading.Report.Name,
            Kind = reading.Report.Kind,
            CollectedAt = reading.CollectedAt,
            ExitCode = reading.ExitCode,
            Verdict = reading.Outcome.Verdict,
            Stale = IsStale(reading.CollectedAt, now, staleAfter),
            Counts = reading.Outcome.Counts,
            ErrorCode = reading.Outcome.ErrorCode,
            SnapshotId = snapshotId,
            Command = reading.Command,
            Stderr = reading.Stderr,
            Text = reading.Text,
        };
}
