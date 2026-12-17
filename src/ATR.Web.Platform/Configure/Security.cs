using ATR.Web.Platform.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ATR.Web.Platform.Configure;

public static class Security
{
    // A nonce-free policy; ng build is configured with inlineCritical: false, so the SPA has no inline
    // script.
    private const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; " +
        "connect-src 'self'; font-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'; " +
        "object-src 'none'";

    // The client uses no device or browser feature of this list, so none is granted to it or to a frame.
    private const string PermissionsPolicy =
        "accelerometer=(), autoplay=(), camera=(), display-capture=(), encrypted-media=(), fullscreen=(), "
        + "geolocation=(), gyroscope=(), magnetometer=(), microphone=(), midi=(), payment=(), "
        + "picture-in-picture=(), publickey-credentials-get=(), screen-wake-lock=(), usb=(), xr-spatial-tracking=()";

    // A year, for this host name alone: no includeSubDomains, since the service does not own the names under its
    // own, and no preload, which is for names in the public DNS.
    private const string StrictTransportSecurity = "max-age=31536000";

    /// <summary>
    /// Sets the security headers on every response and <c>Cache-Control: no-store</c> on every <c>/api</c> response,
    /// since report bodies describe the host's security posture. The headers are set in an <c>OnStarting</c> callback,
    /// which the exception handler's clearing of the response headers does not remove, so an error response carries
    /// them as a success does. <c>Program</c> registers this middleware first.
    /// <para>
    /// Outside Development a response under a name the service answers also carries
    /// <c>Strict-Transport-Security</c>. Every listener speaks HTTPS alone, so the header tells a browser nothing new
    /// about this port; what it adds is that the browser, once it has stored the policy from a connection without
    /// a certificate error, offers no way past such an error afterwards, and takes <c>http://</c> for that host name
    /// to <c>https://</c> on every port. So the policy is given for the service's own names alone
    /// (<see cref="TakesTransportPolicy"/>), and Development is left out because its certificate can be one drawn at
    /// start. An answer Kestrel writes itself, to a request it cannot read, carries none of these headers.
    /// </para>
    /// </summary>
    public static WebApplication UseSecurityHeaders(this WebApplication app)
    {
        var development = app.Environment.IsDevelopment();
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
                headers["Permissions-Policy"] = PermissionsPolicy;
                if (!development && TakesTransportPolicy(context))
                {
                    headers.StrictTransportSecurity = StrictTransportSecurity;
                }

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

    /// <summary>
    /// True when the request's <c>Host</c> is a DNS name of <c>AllowedHosts</c> other than <c>localhost</c>. The
    /// refusal of a request under another name gives that name no policy: a certificate can hold a name the service
    /// does not answer under. <c>localhost</c> is every local program's name, and a policy for it would take each of
    /// their <c>http://localhost</c> ports to HTTPS in that browser for a year. A browser keeps no policy for an
    /// address.
    /// </summary>
    private static bool TakesTransportPolicy(HttpContext context)
    {
        var host = context.Request.Host;
        return context.RequestServices.GetRequiredService<HostCheck>().Answers(host)
               && Uri.CheckHostName(host.Host) == UriHostNameType.Dns
               && !string.Equals(host.Host, "localhost", StringComparison.OrdinalIgnoreCase);
    }
}
