using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ATR.Web.Platform.Configure;

public static class Health
{
    /// <summary>
    /// <c>GET /up</c>: liveness only, plain text. It reads nothing the API serves, so data that is stale or missing
    /// shows in the API's own answers and does not restart the service.
    /// </summary>
    public static WebApplication MapHealth(this WebApplication app)
    {
        app.MapGet("/up", () => TypedResults.Text("up")).ExcludeFromDescription();
        return app;
    }
}
