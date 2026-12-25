using ATR.Web.ServiceModel.Types;
using DagNodes.ATR.Contracts.Records;

namespace ATR.Web.ServiceInterface.Records;

/// <summary>A report's verdict, the code that explains a malformed one, and its counts where the stream was
/// read.</summary>
public sealed record ReportOutcome(AtrReportVerdict Verdict, AtrSnapshotErrorCode? SnapshotErrorCode,
    AtrRecordSeverityCounts? Counts);

/// <summary>Turns a captured exit status and the rows of a stream into a verdict. Pure: no I/O, no clock.</summary>
public static class Verdicts
{
    public static ReportOutcome NotCollected { get; } = new(AtrReportVerdict.NotCollected, null, null);

    /// <summary>A command the collector ended at its timeout: failed, whatever status the end left, and without
    /// counts, since what it wrote is not a whole reading.</summary>
    public static ReportOutcome TimedOut { get; } = new(AtrReportVerdict.Failed, AtrSnapshotErrorCode.TimedOut, null);

    public static ReportOutcome Malformed(AtrSnapshotErrorCode snapshotErrorCode) =>
        new(AtrReportVerdict.Malformed, snapshotErrorCode, null);

    /// <summary>The verdict an exit status states. ATR's 1 and any status it does not document read as failed.</summary>
    public static AtrReportVerdict FromExit(int exitCode) => exitCode switch
    {
        0 => AtrReportVerdict.Clean,
        4 => AtrReportVerdict.Attention,
        5 => AtrReportVerdict.Unreadable,
        2 => AtrReportVerdict.UsageError,
        _ => AtrReportVerdict.Failed,
    };

    /// <summary>A text report: the exit alone decides, and there are no counts.</summary>
    public static ReportOutcome ForText(int exitCode) => new(FromExit(exitCode), null, null);

    /// <summary>
    /// A records report whose stream parsed, with the severity of each row. Exits 0, 4 and 5 are readings and carry
    /// counts; a stream with rows whose fold (<see cref="RecordExit.Fold"/>) differs from the exit is malformed, and
    /// a stream without rows keeps the exit's verdict, since a report that could not form a row still exits 4 or 5.
    /// Any other exit is not a reading, so its counts are absent rather than zero.
    /// </summary>
    public static ReportOutcome ForRecords(int exitCode, IReadOnlyCollection<RecordSeverity> severities)
    {
        ArgumentNullException.ThrowIfNull(severities);
        if (exitCode is not (0 or 4 or 5))
        {
            return new(FromExit(exitCode), null, null);
        }

        if (severities.Count > 0 && RecordExit.Fold(severities) != exitCode)
        {
            return Malformed(AtrSnapshotErrorCode.ExitFoldMismatch);
        }

        var counts = new AtrRecordSeverityCounts
        {
            Ok = severities.Count(s => s == RecordSeverity.Ok),
            Info = severities.Count(s => s == RecordSeverity.Info),
            Attention = severities.Count(s => s == RecordSeverity.Attention),
            Unreadable = severities.Count(s => s == RecordSeverity.Unreadable),
        };
        return new(FromExit(exitCode), null, counts);
    }
}
