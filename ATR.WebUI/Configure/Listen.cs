using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.HostFiltering;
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
    /// service answers in clear text, a key or a session cookie included, so this is off by default.</summary>
    public bool AllowNonLoopback { get; set; }
}

internal static class Listen
{
    /// <summary>
    /// Makes Kestrel's only endpoint the socket systemd passes (<c>atr-webui.socket</c>), or, without one, the address
    /// <c>Listen:Url</c> names, which is validated on start either way. An endpoint configured through Kestrel itself
    /// would listen beside it without this check, so a <c>Kestrel:Endpoints</c> section fails validation; an endpoint
    /// configured in code replaces <c>Urls</c> and <c>ASPNETCORE_URLS</c>. Kestrel serves every socket systemd passes,
    /// so more than one fails validation.
    /// </summary>
    public static WebApplicationBuilder AddListen(this WebApplicationBuilder builder)
    {
        var kestrelEndpoints = builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().Any();
        var passedSockets = PassedSockets(
            Environment.GetEnvironmentVariable("LISTEN_PID"),
            Environment.GetEnvironmentVariable("LISTEN_FDS"),
            Environment.ProcessId);
        builder.Services.AddOptions<ListenOptions>()
            .BindConfiguration(ListenOptions.Section)
            .ValidateDataAnnotations()
            .Validate(_ => !kestrelEndpoints, "Kestrel:Endpoints is not supported; set Listen:Url.")
            .Validate(_ => passedSockets <= 1,
                "systemd passed more than one socket; atr-webui.socket holds one ListenStream.")
            .Validate(options => TryParse(options) is not null,
                "Listen:Url must be http://<loopback address or localhost>:<port>; a non-loopback address also needs Listen:AllowNonLoopback=true.")
            .ValidateOnStart();
        // HTTP/1.0 makes the Host header optional, and the host filter passes a request without one unless told
        // otherwise: such a request would reach the pipeline whatever AllowedHosts holds.
        builder.Services.Configure<HostFilteringOptions>(options => options.AllowEmptyHosts = false);
        builder.Services.AddOptions<KestrelServerOptions>().Configure<IOptions<ListenOptions>>((kestrel, listen) =>
        {
            // A response does not name the server software.
            kestrel.AddServerHeader = false;
            if (passedSockets == 1)
            {
                kestrel.UseSystemd();
                return;
            }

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

    /// <summary>
    /// Returns the number of sockets systemd passed this process: <c>LISTEN_FDS</c> when <c>LISTEN_PID</c> names
    /// <paramref name="processId"/>, and 0 otherwise, so a child that inherits the variables does not take the sockets.
    /// </summary>
    internal static int PassedSockets(string? listenPid, string? listenFds, int processId) =>
        int.TryParse(listenPid, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && pid == processId
        && int.TryParse(listenFds, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            ? count
            : 0;
}
