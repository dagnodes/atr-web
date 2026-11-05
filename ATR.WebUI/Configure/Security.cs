namespace ATR.WebUI.Configure;

internal static class Security
{
    // A nonce-free policy; ng build is configured with inlineCritical: false, so the SPA has no inline
    // script.
    private const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; " +
        "connect-src 'self'; font-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'; " +
        "object-src 'none'";

    /// <summary>
    /// Sets the security headers on every response and <c>Cache-Control: no-store</c> on every <c>/api</c> response,
    /// since report bodies describe the host's security posture. The headers are set in an <c>OnStarting</c> callback,
    /// which the exception handler's clearing of the response headers does not remove, so an error response carries
    /// them as a success does. <c>Program</c> registers this middleware first.
    /// </summary>
    public static WebApplication UseSecurityHeaders(this WebApplication app)
    {
        app.Use((context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers.XContentTypeOptions = "nosniff";
                headers.XFrameOptions = "DENY";
                headers.ContentSecurityPolicy = ContentSecurityPolicy;
                headers["Referrer-Policy"] = "no-referrer";
                headers["Cross-Origin-Opener-Policy"] = "same-origin";
                headers["Cross-Origin-Resource-Policy"] = "same-origin";
                if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
                {
                    headers.CacheControl = "no-store";
                }

                return Task.CompletedTask;
            });
            return next(context);
        });
        return app;
    }
}
