using ATR.WebUI.ServiceModel.Types;

namespace ATR.WebUI.ServiceInterface.Records;

/// <summary>The <c>errorCode</c> values a <see cref="Verdict.Malformed"/> report carries.</summary>
public static class ReportErrorCodes
{
    /// <summary>Standard output is absent, or a records report's output breaks <c>ai-tools-records(5)</c>.</summary>
    public const string StreamMalformed = "stream-malformed";

    /// <summary>The captured exit disagrees with the fold of the stream's severities.</summary>
    public const string ExitFoldMismatch = "exit-fold-mismatch";

    /// <summary>The run directory has no <c>meta</c> file, or the file is not in its <c>KEY=value</c> form.</summary>
    public const string MetaMissing = "meta-missing";

    /// <summary>The report has files but no <c>.exit</c>, or the file is not a decimal status and a line feed.</summary>
    public const string ExitUnreadable = "exit-unreadable";
}

/// <summary>A report's verdict, the code that explains a malformed one, and its counts where the stream was
/// read.</summary>
public sealed record ReportOutcome(Verdict Verdict, string? ErrorCode, SeverityCounts? Counts);

/// <summary>Turns a captured exit status and the rows of a stream into a verdict. Pure: no I/O, no clock.</summary>
public static class Verdicts
{
    public static ReportOutcome NotCollected { get; } = new(Verdict.NotCollected, null, null);

    public static ReportOutcome Malformed(string errorCode) => new(Verdict.Malformed, errorCode, null);

    /// <summary>The verdict an exit status states. ATR's 1 and any status it does not document read as failed.</summary>
    public static Verdict FromExit(int exitCode) => exitCode switch
    {
        0 => Verdict.Clean,
        4 => Verdict.Attention,
        5 => Verdict.Unreadable,
        2 => Verdict.Usage,
        _ => Verdict.Failed,
    };

    /// <summary>The exit a producer reports for these severities (<c>ai-tools-records(5)</c>, SEVERITY AND EXIT
    /// STATUS): 5 when any is unreadable, else 4 when any is attention, else 0.</summary>
    public static int Fold(IEnumerable<Severity> severities)
    {
        var status = 0;
        foreach (var severity in severities)
        {
            if (severity == Severity.Unreadable)
            {
                return 5;
            }

            if (severity == Severity.Attention)
            {
                status = 4;
            }
        }

        return status;
    }

    /// <summary>A text report: the exit alone decides, and there are no counts.</summary>
    public static ReportOutcome ForText(int exitCode) => new(FromExit(exitCode), null, null);

    /// <summary>
    /// A records report whose stream parsed. Exits 0, 4 and 5 are readings and carry counts; a stream with rows whose
    /// fold differs from the exit is malformed, and a stream without rows keeps the exit's verdict, since a report
    /// that could not form a row still exits 4 or 5. Any other exit is not a reading, so its counts are absent rather
    /// than zero.
    /// </summary>
    public static ReportOutcome ForRecords(int exitCode, IReadOnlyCollection<Severity> severities)
    {
        ArgumentNullException.ThrowIfNull(severities);
        if (exitCode is not (0 or 4 or 5))
        {
            return new(FromExit(exitCode), null, null);
        }

        if (severities.Count > 0 && Fold(severities) != exitCode)
        {
            return Malformed(ReportErrorCodes.ExitFoldMismatch);
        }

        var counts = new SeverityCounts
        {
            Ok = severities.Count(s => s == Severity.Ok),
            Info = severities.Count(s => s == Severity.Info),
            Attention = severities.Count(s => s == Severity.Attention),
            Unreadable = severities.Count(s => s == Severity.Unreadable),
        };
        return new(FromExit(exitCode), null, counts);
    }
}
