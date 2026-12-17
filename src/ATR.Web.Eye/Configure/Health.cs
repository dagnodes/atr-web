namespace ATR.Web.Eye.Configure;

internal static class Health
{
    /// <summary>
    /// <c>GET /up</c>: liveness only, plain text. It does not read the snapshot directory, so a stale or missing
    /// snapshot shows in the report verdicts and does not restart the service.
    /// </summary>
    public static WebApplication MapHealth(this WebApplication app)
    {
        app.MapGet("/up", () => TypedResults.Text("up")).ExcludeFromDescription();
        return app;
    }
}
