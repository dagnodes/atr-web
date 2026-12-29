using System.Globalization;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Formatting.Compact;

namespace ATR.Web.Platform.Configure;

/// <summary>
/// An event for the console of an installed service: one line of compact JSON with its message rendered, which a person
/// reads in the journal. Where systemd reads the console, the line starts with the event's priority as
/// <c>sd-daemon(3)</c> defines it (<c>&lt;4&gt;</c> for a Warning). The journal takes the prefix off and stores the
/// priority, so <c>journalctl -p warning</c> finds the event; without it every line of a service has the priority
/// <c>info</c>, whichever stream it was written to.
/// </summary>
internal sealed class JournalFormatter(bool writesPriority) : ITextFormatter
{
    private readonly GuardedEventFormatter _json = new(new RenderedCompactJsonFormatter());

    /// <summary>The formatter for this process's console.</summary>
    public static JournalFormatter ForThisProcess() => new(IsReadByTheJournal(
        Environment.GetEnvironmentVariable("JOURNAL_STREAM"), Environment.GetEnvironmentVariable("SYSTEMD_EXEC_PID"),
        Environment.ProcessId));

    /// <summary>True when systemd started this process and connected its output to the journal. A program of a desktop
    /// session inherits <c>JOURNAL_STREAM</c>, and the process id in <c>SYSTEMD_EXEC_PID</c> is then another
    /// one's.</summary>
    internal static bool IsReadByTheJournal(string? journalStream, string? systemdExecPid, int processId) =>
        !string.IsNullOrEmpty(journalStream)
        && systemdExecPid == processId.ToString(CultureInfo.InvariantCulture);

    public void Format(LogEvent logEvent, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(output);
        if (writesPriority)
        {
            output.Write(PriorityOf(logEvent.Level));
        }

        _json.Format(logEvent, output);
    }

    private static string PriorityOf(LogEventLevel level) => level switch
    {
        LogEventLevel.Fatal => "<2>",
        LogEventLevel.Error => "<3>",
        LogEventLevel.Warning => "<4>",
        LogEventLevel.Information => "<6>",
        _ => "<7>",
    };
}
