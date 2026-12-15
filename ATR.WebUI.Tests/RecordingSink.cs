using System.Globalization;
using Serilog.Core;
using Serilog.Events;

namespace ATR.WebUI.Tests;

/// <summary>
/// A Serilog sink that keeps every event the service's own logging configuration writes, for a test that reads the
/// log as the journal would receive it, scope properties included. A test names it in the configuration
/// (<see cref="Configure"/>), which reaches it through its static <see cref="Instance"/>, and so the tests that use
/// it do not run at the same time as one another.
/// </summary>
public sealed class RecordingSink : ILogEventSink
{
    private readonly List<LogEvent> _events = [];

    public static RecordingSink Instance { get; } = new();

    /// <summary>Adds the sink to the configuration of a host, at <paramref name="minimumLevel"/> for every category,
    /// ASP.NET Core's included, as an operator sets <c>Serilog:MinimumLevel:Default</c> and the shipped
    /// <c>Serilog:MinimumLevel:Override:Microsoft.AspNetCore</c>.</summary>
    internal static void Configure(Microsoft.Extensions.Configuration.IConfiguration configuration, string minimumLevel)
    {
        configuration["Serilog:MinimumLevel:Default"] = minimumLevel;
        configuration["Serilog:MinimumLevel:Override:Microsoft.AspNetCore"] = minimumLevel;
        configuration["Serilog:WriteTo:9:Name"] = "Sink";
        configuration["Serilog:WriteTo:9:Args:sink"] =
            $"{typeof(RecordingSink).FullName}::{nameof(Instance)}, {typeof(RecordingSink).Assembly.GetName().Name}";
    }

    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        lock (_events)
        {
            _events.Add(logEvent);
        }
    }

    public void Clear()
    {
        lock (_events)
        {
            _events.Clear();
        }
    }

    public IReadOnlyList<LogEvent> Events
    {
        get
        {
            lock (_events)
            {
                return [.. _events];
            }
        }
    }

    /// <summary>Each event as one text: its level, its message, every property and its exception.</summary>
    public IReadOnlyList<string> Texts => [.. Events.Select(Text)];

    private static string Text(LogEvent logEvent)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        writer.Write($"{logEvent.Level} {logEvent.RenderMessage(CultureInfo.InvariantCulture)}");
        foreach (var (name, value) in logEvent.Properties)
        {
            writer.Write($" {name}=");
            value.Render(writer, null, CultureInfo.InvariantCulture);
        }

        writer.Write($" {logEvent.Exception}");
        return writer.ToString();
    }
}
