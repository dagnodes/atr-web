using AtrWebui.Configure;
using Serilog;

namespace AtrWebui;

/// <summary>Entry point. Non-static so <c>WebApplicationFactory&lt;Program&gt;</c> can name it.</summary>
public sealed class Program
{
    public static async Task<int> Main(string[] args)
    {
        // The bootstrap logger reports a failure that happens before configuration is read.
        Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateBootstrapLogger();
        try
        {
            var builder = WebApplication.CreateBuilder(args);
            builder.AddLogging();

            var app = builder.Build();
            app.MapHealth();

            await app.RunAsync().ConfigureAwait(false);
            return 0;
        }
        catch (Exception exception) when (exception is not HostAbortedException)
        {
            Log.Fatal(exception, "Host terminated unexpectedly");
            return 1;
        }
        finally
        {
            await Log.CloseAndFlushAsync().ConfigureAwait(false);
        }
    }
}
