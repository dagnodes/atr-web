using ATR.Web.Eye.Configure;
using ATR.Web.Hosting;
using ATR.Web.Platform.Configure;
using ATR.Web.Platform.Endpoints;
using ATR.Web.ServiceInterface.Endpoints;
using ATR.Web.ServiceInterface.Records;
using Serilog;

namespace ATR.Web.Eye;

/// <summary>Entry point. Non-static so <c>WebApplicationFactory&lt;Program&gt;</c> can name it.</summary>
public sealed class Program
{
    public static async Task<int> Main(string[] args)
    {
        // The bootstrap logger reports a failure that happens before configuration is read.
        Log.Logger = Logging.CreateBootstrapLogger();
        try
        {
            var app = Build(CreateBuilder(args));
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

    /// <summary>
    /// The builder <see cref="Main"/> uses. The configuration files are read once, at start, so what the start checks
    /// against them holds while the process runs: a file changed later cannot add a listener or widen
    /// <c>AllowedHosts</c> past the certificate's names.
    /// </summary>
    internal static WebApplicationBuilder CreateBuilder(string[] args) =>
        WebApplication.CreateBuilder([.. args, "--hostBuilder:reloadConfigOnChange=false"]);

    /// <summary>
    /// Registers the services and builds the pipeline. <paramref name="mapEndpoints"/> runs after the application's
    /// endpoints and before the fallbacks and the envelope check, so a test host maps probe endpoints that
    /// pass through the same pipeline.
    /// </summary>
    internal static WebApplication Build(WebApplicationBuilder builder, Action<WebApplication>? mapEndpoints = null)
    {
        builder.AddLogging(Installation.Eye.LogFileName, typeof(Program).Assembly);
        builder.AddClock();
        builder.AddJson();
        builder.AddOpenApiDocument();
        builder.AddErrors();
        builder.AddSnapshots();
        builder.AddWebHosting(Installation.Eye, SnapshotReader.MaxStreamBytes);

        var app = builder.Build();
        app.UseSecurityHeaders();
        app.UseHostCheck();
        app.UseErrors();
        app.UseApiAccess();
        app.UseSpaFiles();
        app.MapHealth();
        app.MapOpenApiDocument();
        app.MapOverviewEndpoints();
        app.MapReportEndpoints();
        app.MapSessionEndpoints();
        mapEndpoints?.Invoke(app);
        app.MapApiFallback();
        app.MapSpaFallback();
        app.VerifyApiEndpoints();
        return app;
    }
}
