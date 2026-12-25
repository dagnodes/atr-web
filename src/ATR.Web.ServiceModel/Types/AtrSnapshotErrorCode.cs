namespace ATR.Web.ServiceModel.Types;

/// <summary>Why a report is <see cref="AtrReportVerdict.Malformed"/>, or <see cref="AtrReportVerdict.Failed"/> without
/// having ended by itself. No member is zero, so a value that was never assigned names none of them.</summary>
public enum AtrSnapshotErrorCode
{
    /// <summary>Standard output is absent, or a records report's output breaks <c>ai-tools-records(5)</c>.</summary>
    StreamMalformed = 1,

    /// <summary>Standard output or standard error is longer than the most the collector saves of one; the service does
    /// not read such a stream.</summary>
    StreamTooLarge = 2,

    /// <summary>The captured exit disagrees with the fold of the stream's severities.</summary>
    ExitFoldMismatch = 3,

    /// <summary>The capture has no <c>meta</c> file, or the file is not in its <c>KEY=value</c> form.</summary>
    MetaMissing = 4,

    /// <summary>The capture has no <c>.exit</c>, or the file is not a decimal status and a line feed.</summary>
    ExitUnreadable = 5,

    /// <summary>The command was still running at its timeout and the collector ended it; the report is
    /// <see cref="AtrReportVerdict.Failed"/>.</summary>
    TimedOut = 6,
}
