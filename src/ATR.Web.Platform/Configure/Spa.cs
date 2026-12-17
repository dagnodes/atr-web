using Microsoft.AspNetCore.Builder;

namespace ATR.Web.Platform.Configure;

public static class Spa
{
    /// <summary>Serves the Angular build in <c>wwwroot/</c>.</summary>
    public static WebApplication UseSpaFiles(this WebApplication app)
    {
        app.UseStaticFiles();
        return app;
    }

    /// <summary>
    /// A path that is not a file and matches no endpoint is a client route and receives <c>index.html</c>. The
    /// <c>/api/{**path}</c> fallback has a literal first segment, so routing prefers it for every <c>/api</c> path.
    /// </summary>
    public static WebApplication MapSpaFallback(this WebApplication app)
    {
        app.MapFallbackToFile("index.html");
        return app;
    }
}
