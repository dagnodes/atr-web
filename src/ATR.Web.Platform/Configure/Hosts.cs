using ATR.Web.Platform.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ATR.Web.Platform.Configure;

public static class Hosts
{
    // The startup filter the web defaults register for AllowedHosts. It is internal to the framework, so its name
    // is what identifies it; HostCheckTests fails when a request under another name is answered by its page.
    private const string FrameworkFilter = "HostFilteringStartupFilter";

    /// <summary>
    /// Registers the names the service answers under (<see cref="TlsHostPolicy"/>: <c>AllowedHosts</c> and
    /// <c>Session:Host</c>) and the check of a request's <c>Host</c> against them (<see cref="HostCheck"/>), and takes
    /// the framework's host filter out. That filter runs as a startup filter, ahead of every middleware of the
    /// application, so its refusal is an HTML page without the envelope or the security headers.
    /// </summary>
    public static WebApplicationBuilder AddHostCheck(this WebApplicationBuilder builder)
    {
        foreach (var filter in builder.Services.Where(service => service.ServiceType == typeof(IStartupFilter)
                     && service.ImplementationType?.Name == FrameworkFilter).ToList())
        {
            builder.Services.Remove(filter);
        }

        builder.Services.AddSingleton(services =>
        {
            // The web defaults split AllowedHosts on ';' and fall back to "*", which the certificate check refuses.
            var hosts = services.GetRequiredService<IOptions<HostFilteringOptions>>().Value.AllowedHosts;
            return new TlsHostPolicy([.. hosts], services.GetRequiredService<IOptions<BrowserSessionOptions>>().Value.Host);
        });
        builder.Services.AddSingleton<HostCheck>();
        return builder;
    }

    /// <summary>
    /// Puts the host check behind the security headers, which its refusal carries, and ahead of routing, so a request
    /// under another name matches no endpoint and its answer is <c>ErrorResponse</c> on every path. Routing is
    /// placed here in code: left to the host, it would run ahead of every middleware of the application.
    /// </summary>
    public static WebApplication UseHostCheck(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (await context.RequestServices.GetRequiredService<HostCheck>().AllowAsync(context).ConfigureAwait(false))
            {
                await next(context).ConfigureAwait(false);
            }
        });
        app.UseRouting();
        return app;
    }
}
