using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Filters;
using Serilog.Formatting.Compact;

namespace ATR.Web.Platform.Configure;

public static class Logging
{
    /// <summary>Serilog to the console: plain text in Development, compact JSON elsewhere for journald. No event
    /// carries the request's path or query, whatever the configuration sets: the framework's events below Warning are
    /// dropped (<see cref="IsFrameworkDetail"/>), and the request scope's path is taken off the others
    /// (<see cref="WithoutRequestPath"/>).</summary>
    public static WebApplicationBuilder AddLogging(this WebApplicationBuilder builder)
    {
        var development = builder.Environment.IsDevelopment();
        builder.Services.AddSerilog(configuration =>
        {
            configuration.ReadFrom.Configuration(builder.Configuration);
            configuration.Enrich.With<WithoutRequestPath>();
            configuration.Filter.ByExcluding(IsFrameworkDetail);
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

    private static readonly Func<LogEvent, bool> FromFramework = Matching.FromSource("Microsoft.AspNetCore");

    /// <summary>
    /// True for an event of ASP.NET Core below Warning. Its request events write the URL, path and query, in the
    /// message and as properties (<c>Request starting … {Path}{QueryString}</c>, <c>Request finished …</c>), as do
    /// routing's and the static files' events at Debug, and Kestrel's of a bad request line; a key pasted into a URL
    /// would reach the journal with them, and a client would write two lines for each request it sends. A filter in
    /// the code holds whatever level <c>Serilog:MinimumLevel:Override</c> sets for the category; the service's own
    /// lines say what a request did (<c>Access/LogText.cs</c>).
    /// </summary>
    internal static bool IsFrameworkDetail(LogEvent logEvent) =>
        logEvent.Level < LogEventLevel.Warning && FromFramework(logEvent);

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
