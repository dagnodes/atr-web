using Serilog;
using Serilog.Formatting.Compact;

namespace ATR.WebUI.Configure;

internal static class Logging
{
    /// <summary>Serilog to the console: plain text in Development, compact JSON elsewhere for journald.</summary>
    public static WebApplicationBuilder AddLogging(this WebApplicationBuilder builder)
    {
        var development = builder.Environment.IsDevelopment();
        builder.Services.AddSerilog(configuration =>
        {
            configuration.ReadFrom.Configuration(builder.Configuration);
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
}
