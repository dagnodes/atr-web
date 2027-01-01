using System.Diagnostics;
using System.Globalization;
using System.Text;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Parsing;

namespace ATR.Web.Platform.Configure;

/// <summary>
/// What every event passes before it reaches the journal or the log file, whoever wrote it, the framework included:
/// an exception is written as its <see cref="ExceptionSummary"/>, and an event has at most <see cref="MaxEventBytes"/>
/// bytes. A longer one is replaced by an event of the same time, level and trace that states its length and its
/// template, so each line stays one whole JSON object and none takes a file far past its size.
/// <para>With <paramref name="source"/> every event has the fields of that <see cref="LogSource"/>, a replaced one too,
/// so the events of several hosts and versions stay apart where a program collects their files. The journal has the
/// host's name of its own.</para>
/// </summary>
internal sealed class GuardedEventFormatter(ITextFormatter json, LogSource? source = null) : ITextFormatter
{
    /// <summary>Under the 48 KiB at which journald by default breaks a service's line in two (<c>LineMax=</c> of
    /// <c>journald.conf(5)</c>), and about fifty times an ordinary event.</summary>
    public const int MaxEventBytes = 32 * 1024;

    private const int MaxTemplateLength = 500;

    private static readonly MessageTemplate TooLong = new MessageTemplateParser().Parse(
        "An event of {Bytes} bytes is left out, since the log holds at most {MaxBytes} for one; its template: {Template}");

    public void Format(LogEvent logEvent, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(output);
        var exception = logEvent.Exception is { } thrown
            ? ExceptionSummary.Of(thrown, withMessages: logEvent.Level == LogEventLevel.Fatal)
            : null;
        var line = Render(Copy(logEvent, logEvent.MessageTemplate,
            logEvent.Properties.Select(pair => new LogEventProperty(pair.Key, pair.Value)), exception));
        var bytes = Encoding.UTF8.GetByteCount(line);
        output.Write(bytes <= MaxEventBytes ? line : Render(LeaveOut(logEvent, bytes)));
    }

    private string Render(LogEvent logEvent)
    {
        using var line = new StringWriter(CultureInfo.InvariantCulture);
        json.Format(logEvent, line);
        return line.ToString();
    }

    private LogEvent LeaveOut(LogEvent logEvent, int bytes)
    {
        var template = logEvent.MessageTemplate.Text;
        List<LogEventProperty> properties =
        [
            new("Bytes", new ScalarValue(bytes)),
            new("MaxBytes", new ScalarValue(MaxEventBytes)),
            new("Template", new ScalarValue(template.Length <= MaxTemplateLength ? template : template[..MaxTemplateLength])),
        ];
        return Copy(logEvent, TooLong, properties, exception: null);
    }

    private LogEvent Copy(LogEvent logEvent, MessageTemplate template, IEnumerable<LogEventProperty> properties,
        Exception? exception)
    {
        var copy = new LogEvent(logEvent.Timestamp, logEvent.Level, exception, template, properties,
            logEvent.TraceId ?? default(ActivityTraceId), logEvent.SpanId ?? default(ActivitySpanId));
        foreach (var (name, value) in source?.Fields() ?? [])
        {
            if (value is null)
            {
                copy.RemovePropertyIfPresent(name);
            }
            else
            {
                copy.AddOrUpdateProperty(new LogEventProperty(name, new ScalarValue(value)));
            }
        }

        return copy;
    }
}
