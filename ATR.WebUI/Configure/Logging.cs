using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace ATR.WebUI.Configure;

internal static class Logging
{
    /// <summary>Serilog to the console: plain text in Development, compact JSON elsewhere for journald. No event
    /// carries the request's path (<see cref="WithoutRequestPath"/>).</summary>
    public static WebApplicationBuilder AddLogging(this WebApplicationBuilder builder)
    {
        var development = builder.Environment.IsDevelopment();
        builder.Services.AddSerilog(configuration =>
        {
            configuration.ReadFrom.Configuration(builder.Configuration);
            configuration.Enrich.With<WithoutRequestPath>();
            if (development)
            {
                configuration.WriteTo.Console();
            }
            else
            {
                configuration.WriteTo.Console(new CompactJsonFormatter());
            }
        });
        return builder;
    }

    /// <summary>
    /// Takes the <c>RequestPath</c> of the framework's request scope off every event. The scope adds it to each line
    /// written while a request runs, at any level, and the compact JSON writes every property to the journal; the path
    /// is the client's text, and holds whatever was pasted into it, an API key included. A line that needs the request
    /// names the route its endpoint matched, and <c>RequestId</c> ties it to the request.
    /// </summary>
    internal sealed class WithoutRequestPath : ILogEventEnricher
    {
        public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
        {
            ArgumentNullException.ThrowIfNull(logEvent);
            logEvent.RemovePropertyIfPresent("RequestPath");
        }
    }
}
