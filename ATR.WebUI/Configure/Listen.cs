using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;

namespace ATR.WebUI.Configure;

/// <summary>Configuration section <c>Listen</c>.</summary>
internal sealed class ListenOptions
{
    public const string Section = "Listen";

    /// <summary><c>http://</c>, a loopback IP literal or <c>localhost</c>, and a port (80 when absent).</summary>
    [Required]
    public string Url { get; set; } = "";

    /// <summary>Accepts an address outside loopback. Report bodies describe the host's security posture and the
    /// service has no authentication, so this is off by default.</summary>
    public bool AllowNonLoopback { get; set; }
}

internal static class Listen
{
    /// <summary>
    /// Binds <c>Listen</c>, validates it on start and makes it Kestrel's only endpoint. An endpoint configured through
    /// Kestrel itself would listen beside it without this check, so a <c>Kestrel:Endpoints</c> section fails
    /// validation; an endpoint configured in code replaces <c>Urls</c> and <c>ASPNETCORE_URLS</c>.
    /// </summary>
    public static WebApplicationBuilder AddListen(this WebApplicationBuilder builder)
    {
        var kestrelEndpoints = builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().Any();
        builder.Services.AddOptions<ListenOptions>()
            .BindConfiguration(ListenOptions.Section)
            .ValidateDataAnnotations()
            .Validate(_ => !kestrelEndpoints, "Kestrel:Endpoints is not supported; set Listen:Url.")
            .Validate(options => TryParse(options) is not null,
                "Listen:Url must be http://<loopback address or localhost>:<port>; a non-loopback address also needs Listen:AllowNonLoopback=true.")
            .ValidateOnStart();
        builder.Services.AddOptions<KestrelServerOptions>().Configure<IOptions<ListenOptions>>((kestrel, listen) =>
        {
            // A response does not name the server software.
            kestrel.AddServerHeader = false;
            // Unparseable options fail ValidateOnStart before Kestrel binds; nothing is configured for them here.
            switch (TryParse(listen.Value))
            {
                case (null, var port):
                    kestrel.ListenLocalhost(port);
                    break;
                case ({ } address, var port):
                    kestrel.Listen(address, port);
                    break;
            }
        });
        return builder;
    }

    /// <summary>
    /// Returns the address and port <see cref="ListenOptions.Url"/> names, the address null for <c>localhost</c>, or
    /// null when the URL is not plain <c>http</c> without a path, query, fragment or user information, has a host
    /// other than <c>localhost</c> or an IP literal, or names an address outside loopback without <see cref="ListenOptions.AllowNonLoopback"/>.
    /// </summary>
    internal static (IPAddress? Address, int Port)? TryParse(ListenOptions options)
    {
        if (!Uri.TryCreate(options.Url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttp
            || uri.UserInfo.Length > 0 || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            return null;
        }

        if (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return (null, uri.Port);
        }

        if (!IPAddress.TryParse(uri.DnsSafeHost, out var address))
        {
            return null;
        }

        return IPAddress.IsLoopback(address) || options.AllowNonLoopback ? (address, uri.Port) : null;
    }
}
