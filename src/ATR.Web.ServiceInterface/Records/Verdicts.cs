using ATR.Web.ServiceModel.Types;
using DagNodes.ATR.Contracts.Records;

namespace ATR.Web.ServiceInterface.Records;

/// <summary>The <c>snapshotErrorCode</c> values: why a report is <see cref="AtrReportVerdict.Malformed"/>, and the one
/// <see cref="AtrReportVerdict.Failed"/> report the collector ended.</summary>
public static class SnapshotErrorCodes
{
    /// <summary>Standard output is absent, or a records report's output breaks <c>ai-tools-records(5)</c>.</summary>
    public const string StreamMalformed = "stream-malformed";

    /// <summary>Standard output or standard error is longer than <see cref="SnapshotReader.MaxStreamBytes"/>, the
    /// most the collector saves of one; the reader does not read such a stream.</summary>
    public const string StreamTooLarge = "stream-too-large";

    /// <summary>The captured exit disagrees with the fold of the stream's severities.</summary>
    public const string ExitFoldMismatch = "exit-fold-mismatch";

    /// <summary>The capture has no <c>meta</c> file, or the file is not in its <c>KEY=value</c> form.</summary>
    public const string MetaMissing = "meta-missing";

    /// <summary>The capture has no <c>.exit</c>, or the file is not a decimal status and a line feed.</summary>
    public const string ExitUnreadable = "exit-unreadable";

    /// <summary>The command was still running at its timeout and the collector ended it; the report is
    /// <see cref="AtrReportVerdict.Failed"/>.</summary>
    public const string TimedOut = "timed-out";
}

/// <summary>A report's verdict, the code that explains a malformed one, and its counts where the stream was
/// read.</summary>
public sealed record ReportOutcome(AtrReportVerdict Verdict, string? SnapshotErrorCode, AtrRecordSeverityCounts? Counts);

/// <summary>Turns a captured exit status and the rows of a stream into a verdict. Pure: no I/O, no clock.</summary>
public static class Verdicts
{
    public static ReportOutcome NotCollected { get; } = new(AtrReportVerdict.NotCollected, null, null);

    /// <summary>A command the collector ended at its timeout: failed, whatever status the end left, and without
    /// counts, since what it wrote is not a whole reading.</summary>
    public static ReportOutcome TimedOut { get; } = new(AtrReportVerdict.Failed, SnapshotErrorCodes.TimedOut, null);

    public static ReportOutcome Malformed(string snapshotErrorCode) =>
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
            return Malformed(SnapshotErrorCodes.ExitFoldMismatch);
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
