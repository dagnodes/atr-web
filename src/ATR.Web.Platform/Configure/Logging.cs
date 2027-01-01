using System.Globalization;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Core;
using Serilog.Debugging;
using Serilog.Events;
using Serilog.Filters;
using Serilog.Formatting.Compact;
using Serilog.Parsing;

namespace ATR.Web.Platform.Configure;

public static class Logging
{
    private const long MiB = 1024 * 1024;

    private static readonly MessageTemplate FailureTemplate =
        new MessageTemplateParser().Parse("The log could not write an event: {Failure}");

    /// <summary>
    /// Serilog to the console, plain text in Development and <see cref="JournalFormatter"/> elsewhere, and to a file
    /// where <see cref="LogFileOptions.Directory"/> names a directory.
    /// <para>The file is <c><paramref name="fileName"/>-yyyyMMdd.log</c>, a new one each day of the host's time, and
    /// every line of it is one event as a JSON object (CLEF), an exception included, so a program that follows
    /// the file parses each line by itself. The message is stored as its template and values, by which a log server
    /// groups events. A file takes the group of its directory and its mode from the unit's umask.</para>
    /// <para><see cref="GuardedEventFormatter"/> stands before the file, and before the console outside Development: it
    /// decides which exception's message is written and holds an event to a length. An event of the file has the
    /// fields of <see cref="LogSource"/>: the host's name, the name and the version of <paramref name="application"/>,
    /// and .NET's version.</para>
    /// <para>No event carries the request's path or query, whatever the configuration sets: the framework's events
    /// below Warning are dropped (<see cref="IsFrameworkDetail"/>), and the request scope's path is taken off the
    /// others (<see cref="WithoutRequestPath"/>).</para>
    /// </summary>
    public static WebApplicationBuilder AddLogging(this WebApplicationBuilder builder, string fileName,
        Assembly application)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        var source = LogSource.Of(application);
        builder.Services.AddOptions<LogFileOptions>()
            .BindConfiguration(LogFileOptions.Section)
            .ValidateDataAnnotations()
            .Validate(options => options.Directory.Length == 0 || Path.IsPathFullyQualified(options.Directory),
                "LogFile:Directory must be an absolute path.")
            // The sink would create a directory that is missing, with the modes the umask leaves.
            .Validate(options => options.Directory.Length == 0 || Directory.Exists(options.Directory),
                "LogFile:Directory names a directory that does not exist or that the service cannot reach.")
            .ValidateOnStart();
        var development = builder.Environment.IsDevelopment();
        var journal = JournalFormatter.ForThisProcess();
        ReportFailures(journal);
        builder.Services.AddSerilog((services, configuration) =>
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
                configuration.WriteTo.Console(journal);
            }

            var file = services.GetRequiredService<IOptions<LogFileOptions>>().Value;
            if (file.Directory.Length > 0)
            {
                configuration.WriteTo.File(new GuardedEventFormatter(new CompactJsonFormatter(), source),
                    Path.Combine(file.Directory, fileName + "-.log"), rollingInterval: RollingInterval.Day,
                    rollOnFileSizeLimit: true, fileSizeLimitBytes: file.MaxFileMiB * MiB,
                    retainedFileCountLimit: file.RetainedFiles);
            }
        });
        return builder;
    }

    /// <summary>The logger of a start that fails before the configuration is read, in the form of the installed
    /// service's console. <see cref="AddLogging"/>'s logger replaces it.</summary>
    public static ILogger CreateBootstrapLogger() =>
        new LoggerConfiguration().WriteTo.Console(JournalFormatter.ForThisProcess()).CreateBootstrapLogger();

    /// <summary>Writes what a sink could not do to standard error, as an event of its own. Serilog keeps such
    /// a failure to itself otherwise, and a file that could not be opened is not tried again for some time. The line
    /// does not go through a logger, whose sinks could fail in turn.</summary>
    private static void ReportFailures(JournalFormatter formatter) => SelfLog.Enable(failure =>
    {
        using var line = new StringWriter(CultureInfo.InvariantCulture);
        formatter.Format(new LogEvent(TimeProvider.System.GetUtcNow(), LogEventLevel.Error, null, FailureTemplate,
            [new LogEventProperty("Failure", new ScalarValue(failure))]), line);
        Console.Error.Write(line.ToString());
    });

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
