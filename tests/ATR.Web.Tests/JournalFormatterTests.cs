using System.Text.Json;
using ATR.Web.Platform.Configure;
using Serilog.Events;
using Serilog.Parsing;

namespace ATR.Web.Tests;

/// <summary>A line of the installed service's console: one JSON object with its message rendered, behind the priority
/// the journal stores it with, and without that prefix where the journal does not read the console.</summary>
[TestFixture]
public sealed class JournalFormatterTests
{
    private static string Format(bool writesPriority, LogEventLevel level)
    {
        using var output = new StringWriter();
        new JournalFormatter(writesPriority).Format(new LogEvent(DateTimeOffset.UnixEpoch, level,
            new InvalidOperationException("first line\nsecond line"), new MessageTemplateParser().Parse("Memory limit: {MemoryLimit}"),
            [new LogEventProperty("MemoryLimit", new ScalarValue("512 MiB\n<0>forged"))]), output);
        return output.ToString();
    }

    [TestCase(LogEventLevel.Fatal, "<2>")]
    [TestCase(LogEventLevel.Error, "<3>")]
    [TestCase(LogEventLevel.Warning, "<4>")]
    [TestCase(LogEventLevel.Information, "<6>")]
    [TestCase(LogEventLevel.Debug, "<7>")]
    [TestCase(LogEventLevel.Verbose, "<7>")]
    public void AnEventIsOneLineBehindItsPriority(LogEventLevel level, string prefix)
    {
        var line = Format(writesPriority: true, level);
        using var document = JsonDocument.Parse(line[prefix.Length..]);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(line, Does.StartWith(prefix + "{"));
            Assert.That(line.TrimEnd('\n'), Does.Not.Contain("\n"), "a value's line break does not start a line");
            Assert.That(document.RootElement.GetProperty("@m").GetString(), Does.StartWith("Memory limit: \"512 MiB"));
            Assert.That(document.RootElement.GetProperty("MemoryLimit").GetString(), Is.EqualTo("512 MiB\n<0>forged"));
            Assert.That(document.RootElement.GetProperty("@x").GetString(), level == LogEventLevel.Fatal
                ? Does.Contain("first line\nsecond line")
                : Does.Not.Contain("first line"), "GuardedEventFormatter leaves the message out");
        }
    }

    [Test]
    public void WithoutTheJournalALineIsTheObjectAlone() =>
        Assert.That(Format(writesPriority: false, LogEventLevel.Warning), Does.StartWith("{"));

    [TestCase("8:12345", "4711", true)]
    [TestCase("8:12345", "4710", false, Description = "started by a program that systemd started")]
    [TestCase("8:12345", null, false)]
    [TestCase("", "4711", false)]
    [TestCase(null, "4711", false, Description = "the output goes elsewhere")]
    public void TheJournalReadsAProcessSystemdStarted(string? journalStream, string? systemdExecPid, bool expected) =>
        Assert.That(JournalFormatter.IsReadByTheJournal(journalStream, systemdExecPid, 4711), Is.EqualTo(expected));
}
