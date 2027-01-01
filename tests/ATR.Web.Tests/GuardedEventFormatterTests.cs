using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using ATR.Web.Platform.Configure;
using Microsoft.AspNetCore.Http;
using Serilog.Events;
using Serilog.Formatting.Compact;
using Serilog.Parsing;

namespace ATR.Web.Tests;

/// <summary>What the journal and the log file hold of an event, whoever wrote it: an exception without a message at any
/// depth, and one JSON object in one line of a bounded length.</summary>
[TestFixture]
public sealed class GuardedEventFormatterTests
{
    private static readonly string Secret = TestCredentials.ApiKey;

    private static LogEvent Event(LogEventLevel level, Exception? exception, params (string Name, string Value)[] properties) =>
        new(DateTimeOffset.UnixEpoch, level, exception, new MessageTemplateParser().Parse("{Method} {Route} failed"),
            properties.Select(property => new LogEventProperty(property.Name, new ScalarValue(property.Value))),
            ActivityTraceId.CreateFromString("0af7651916cd43dd8448eb211c80319c"), ActivitySpanId.CreateFromString("b7ad6b7169203331"));

    private static (string Line, JsonElement Json) Format(LogEvent logEvent)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        new GuardedEventFormatter(new CompactJsonFormatter()).Format(logEvent, output);
        var line = output.ToString();
        using var document = JsonDocument.Parse(line);
        Assert.That(line.TrimEnd('\n'), Does.Not.Contain("\n"));
        Assert.That(Encoding.UTF8.GetByteCount(line), Is.LessThanOrEqualTo(32 * 1024));
        return (line, document.RootElement.Clone());
    }

    /// <summary>An exception as a handler throws it, with a stack trace, around another one.</summary>
    private static InvalidOperationException Thrown(string message, Exception? inner = null)
    {
        try
        {
            throw new InvalidOperationException(message, inner);
        }
        catch (InvalidOperationException exception)
        {
            return exception;
        }
    }

    [TestCase(LogEventLevel.Error)]
    [TestCase(LogEventLevel.Warning)]
    [TestCase(LogEventLevel.Information)]
    public void NoMessageOfAnExceptionIsWrittenWhateverItsDepth(LogEventLevel level)
    {
        var exception = Thrown("outer " + Secret, Thrown("middle " + Secret, new FormatException("inner " + Secret)));
        var (line, json) = Format(Event(level, exception, ("Method", "GET"), ("Route", "/api/overview")));
        var text = json.GetProperty("@x").GetString()!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(line, Does.Not.Contain(Secret).And.Not.Contain("outer").And.Not.Contain("inner "));
            Assert.That(text, Does.StartWith("System.InvalidOperationException (0x80131509)\n   at "));
            Assert.That(text, Does.Contain(nameof(Thrown)), "the methods it passed through");
            Assert.That(text, Does.EndWith("\n ---> System.FormatException (0x80131537)"));
            Assert.That(json.GetProperty("@mt").GetString(), Is.EqualTo("{Method} {Route} failed"));
            Assert.That(json.GetProperty("Route").GetString(), Is.EqualTo("/api/overview"));
            Assert.That(json.GetProperty("@tr").GetString(), Is.EqualTo("0af7651916cd43dd8448eb211c80319c"));
            Assert.That(json.GetProperty("@sp").GetString(), Is.EqualTo("b7ad6b7169203331"));
        }
    }

    /// <summary>The path in the message of a file's error tells one fault of the host from another. An exception
    /// derived from one of these types is another kind: <see cref="BadHttpRequestException"/> is an
    /// <see cref="IOException"/>, and its message can quote the request.</summary>
    [Test]
    public void AFileErrorKeepsItsMessageAndNoOtherDoes()
    {
        Exception[] kept =
        [
            new IOException("No space left on device", 28), new FileNotFoundException("the path"),
            new DirectoryNotFoundException("the path"), new UnauthorizedAccessException("the path"),
        ];
        Exception[] leftOut =
        [
            new BadHttpRequestException(Secret), new KeyNotFoundException(Secret), new FormatException(Secret),
            new ArgumentException(Secret), new JsonException(Secret), new EndOfStreamException(Secret),
        ];
        using (Assert.EnterMultipleScope())
        {
            foreach (var exception in kept)
            {
                var (_, json) = Format(Event(LogEventLevel.Error, Thrown(Secret, exception)));
                Assert.That(json.GetProperty("@x").GetString(), Does.EndWith($" ---> {exception.GetType()} (0x{exception.HResult:X8}): {exception.Message}")
                    .And.Not.Contain(Secret), "inside an exception whose own message is left out");
            }

            foreach (var exception in leftOut)
            {
                Assert.That(Format(Event(LogEventLevel.Error, exception)).Line, Does.Not.Contain(Secret), exception.GetType().Name);
            }
        }
    }

    /// <summary>A start that failed says why: the message names the setting or the file.</summary>
    [Test]
    public void AFatalEventKeepsTheMessages()
    {
        var (_, json) = Format(Event(LogEventLevel.Fatal, Thrown("Listen:Url is wrong", new IOException("the file /x"))));
        Assert.That(json.GetProperty("@x").GetString(), Does.StartWith("System.InvalidOperationException (0x80131509): Listen:Url is wrong\n")
            .And.Contain("System.IO.IOException").And.Contain(": the file /x"));
    }

    /// <summary>A long message, a long chain and characters that JSON writes as six do not take a line past its
    /// bound.</summary>
    [Test]
    public void AnExceptionOfAnySizeIsOneBoundedEvent()
    {
        var chain = Thrown(new string('\u0001', 1_000_000));
        for (var depth = 0; depth < 200; depth++)
        {
            chain = Thrown(new string('\u0001', 10_000), chain);
        }

        var (_, error) = Format(Event(LogEventLevel.Error, chain));
        var (_, fatal) = Format(Event(LogEventLevel.Fatal, chain));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(error.GetProperty("@x").GetString()!.Length, Is.LessThanOrEqualTo(12 * 1024));
            Assert.That(error.GetProperty("@x").GetString(), Does.EndWith(" (cut)"));
            Assert.That(fatal.GetProperty("@l").GetString(), Is.EqualTo("Fatal"));
        }
    }

    /// <summary>Exceptions that each passed through many methods are cut to the summary's own length, so the event is
    /// written with what it holds beside them and not replaced.</summary>
    [Test]
    public void DeepStackTracesAreCutAndTheEventIsKept()
    {
        Exception? chain = null;
        for (var count = 0; count < 8; count++)
        {
            chain = Deep(200, chain);
        }

        var (_, json) = Format(Event(LogEventLevel.Error, chain, ("Route", "/api/overview")));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(chain!.StackTrace, Has.Length.GreaterThan(12 * 1024));
            Assert.That(json.GetProperty("@x").GetString(), Has.Length.EqualTo(12 * 1024).And.EndsWith(" (cut)"));
            Assert.That(json.GetProperty("@x").GetString()!.Split(" ---> "), Has.Length.EqualTo(3),
                "one long stack trace does not leave out the exceptions inside");
            Assert.That(json.GetProperty("Route").GetString(), Is.EqualTo("/api/overview"));
        }

        static InvalidOperationException Deep(int frames, Exception? inner)
        {
            try
            {
                Descend(frames, inner);
            }
            catch (InvalidOperationException exception)
            {
                return exception;
            }

            throw new UnreachableException();
        }

        static int Descend(int frames, Exception? inner) =>
            frames == 0 ? throw new InvalidOperationException("deep", inner) : Descend(frames - 1, inner) + 1;
    }

    /// <summary>An event that is too long by its values is replaced by one that says so: the values are not in it, and
    /// its time, level, template and trace are.</summary>
    [Test]
    public void AnEventPastTheBoundIsReplaced()
    {
        var (line, json) = Format(Event(LogEventLevel.Warning, Thrown("x"), ("Method", new string('é', 20_000)), ("Route", Secret)));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(line, Does.Not.Contain("éé").And.Not.Contain(Secret));
            Assert.That(json.GetProperty("@mt").GetString(), Does.StartWith("An event of {Bytes} bytes is left out"));
            Assert.That(json.GetProperty("Bytes").GetInt32(), Is.GreaterThan(40_000), "bytes, not characters");
            Assert.That(json.GetProperty("Template").GetString(), Is.EqualTo("{Method} {Route} failed"));
            Assert.That(json.GetProperty("@l").GetString(), Is.EqualTo("Warning"));
            Assert.That(json.GetProperty("@tr").GetString(), Is.EqualTo("0af7651916cd43dd8448eb211c80319c"));
            Assert.That(json.TryGetProperty("@x", out _), Is.False);
        }
    }

    [Test]
    public void TheBoundIsToTheByte()
    {
        var filler = (32 * 1024) - FormatUnchecked("");
        var (_, whole) = Format(Event(LogEventLevel.Warning, null, ("Method", new string('a', filler))));
        var (_, replaced) = Format(Event(LogEventLevel.Warning, null, ("Method", new string('a', filler + 1))));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(whole.GetProperty("Method").GetString(), Has.Length.EqualTo(filler));
            Assert.That(replaced.TryGetProperty("Method", out _), Is.False);
        }

        static int FormatUnchecked(string value)
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            new CompactJsonFormatter().Format(Event(LogEventLevel.Warning, null, ("Method", value)), output);
            return output.ToString().Length;
        }
    }

    /// <summary>With a source every event has its fields, a replaced one too, and each stands in place of a value an
    /// event brings under that name.</summary>
    [Test]
    public void EveryEventHasTheFieldsOfItsSource()
    {
        var formatter = new GuardedEventFormatter(new CompactJsonFormatter(),
            new LogSource("host-1", "Some.App", "1.2.3+abc", "10.0.1"));
        string[] SourceIn(params (string Name, string Value)[] properties)
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            formatter.Format(Event(LogEventLevel.Warning, null, properties), output);
            using var document = JsonDocument.Parse(output.ToString());
            return [.. new[] { "MachineName", "Application", "ApplicationVersion", "DotNetVersion" }
                .Select(name => document.RootElement.GetProperty(name).GetString()!)];
        }

        string[] expected = ["host-1", "Some.App", "1.2.3+abc", "10.0.1"];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(SourceIn(("Method", "GET")), Is.EqualTo(expected));
            Assert.That(SourceIn(("Method", new string('a', 40_000))), Is.EqualTo(expected), "a replaced event");
            Assert.That(SourceIn(("MachineName", "another"), ("Application", "another"), ("ApplicationVersion", "9"),
                ("DotNetVersion", "9")), Is.EqualTo(expected));
        }
    }

    /// <summary>A source without a version leaves the field out, and a value an event brings under that name does not
    /// stand in for it.</summary>
    [Test]
    public void ASourceWithoutAVersionLeavesTheFieldOut()
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        new GuardedEventFormatter(new CompactJsonFormatter(), new LogSource("host-1", "Some.App", null, "10.0.1"))
            .Format(Event(LogEventLevel.Warning, null, ("ApplicationVersion", "9")), output);
        using var document = JsonDocument.Parse(output.ToString());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(document.RootElement.TryGetProperty("ApplicationVersion", out _), Is.False);
            Assert.That(document.RootElement.GetProperty("Application").GetString(), Is.EqualTo("Some.App"));
        }
    }

    /// <summary>The source of a process names the given assembly with the whole version its build stated, whatever
    /// its form: a prerelease or a build without a commit is one too.</summary>
    [Test]
    public void TheSourceOfAnAssemblyHasItsNameAndItsVersion()
    {
        var assembly = typeof(ATR.Web.Eye.Program).Assembly;
        var source = LogSource.Of(assembly);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(source.Application, Is.EqualTo("ATR.Web.Eye"));
            Assert.That(source.ApplicationVersion, Is.Not.Empty.And.EqualTo(
                assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion));
            Assert.That(source.DotNetVersion, Is.EqualTo(Environment.Version.ToString()));
            Assert.That(source.MachineName, Is.EqualTo(Environment.MachineName));
        }
    }

    /// <summary>Without a machine's name an ordinary event is written as Serilog's formatter writes it.</summary>
    [Test]
    public void AnOrdinaryEventIsUnchanged()
    {
        var logEvent = new LogEvent(DateTimeOffset.UnixEpoch, LogEventLevel.Information, null,
            new MessageTemplateParser().Parse("up"), [new LogEventProperty("Count", new ScalarValue(3))]);
        using var expected = new StringWriter(CultureInfo.InvariantCulture);
        new CompactJsonFormatter().Format(logEvent, expected);
        Assert.That(Format(logEvent).Line, Is.EqualTo(expected.ToString()));
    }
}
