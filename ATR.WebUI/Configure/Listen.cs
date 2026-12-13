using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using ATR.WebUI.ServiceInterface.Access;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using KestrelListenOptions = Microsoft.AspNetCore.Server.Kestrel.Core.ListenOptions;

namespace ATR.WebUI.Configure;

/// <summary>Configuration section <c>Listen</c>.</summary>
internal sealed class ListenOptions
{
    public const string Section = "Listen";

    /// <summary><c>https://</c>, a loopback IP literal or <c>localhost</c>, and a port (443 when absent). The service
    /// binds it when systemd passes no socket.</summary>
    [Required]
    public string Url { get; set; } = "";

    /// <summary>Accepts an address outside loopback in <see cref="Url"/>. Report bodies describe the host's security
    /// posture, and such an address is the operator's to qualify (README.md), so this is off by default.</summary>
    public bool AllowNonLoopback { get; set; }
}

/// <summary>The listening sockets systemd passed this process (<c>sd_listen_fds(3)</c>), as their descriptors. A
/// test registers its own before <c>Program.Build</c>, with the descriptors of sockets it opened.</summary>
internal sealed class SystemdSockets(IReadOnlyList<ulong> handles)
{
    private const int FirstDescriptor = 3;

    public IReadOnlyList<ulong> Handles { get; } = handles;

    public static SystemdSockets FromEnvironment() =>
        new([.. Enumerable.Range(0, Listen.PassedSockets(Environment.GetEnvironmentVariable("LISTEN_PID"),
                Environment.GetEnvironmentVariable("LISTEN_FDS"), Environment.ProcessId))
            .Select(index => (ulong)(FirstDescriptor + index))]);
}

internal static class Listen
{
    /// <summary>
    /// Makes Kestrel's endpoints every socket systemd passes (<c>atr-webui.socket</c>, with the addresses its drop-ins
    /// add), or, without one, the address <c>Listen:Url</c> names, which is validated on start either way. An endpoint
    /// configured through Kestrel itself would listen beside them without this check, so a <c>Kestrel:Endpoints</c>
    /// section fails validation; an endpoint configured in code replaces <c>Urls</c> and <c>ASPNETCORE_URLS</c>.
    /// Every endpoint speaks HTTPS alone, with TLS 1.3 and HTTP/1.1: those are the code's, not settings, so no
    /// configuration loosens them. A request in clear text fails the TLS handshake; no listener redirects it.
    /// </summary>
    public static WebApplicationBuilder AddListen(this WebApplicationBuilder builder)
    {
        var kestrelEndpoints = builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().Any();
        // preferHostingUrls makes Kestrel bind the hosting URLs (urls, ASPNETCORE_URLS) in place of the endpoints
        // configured below, without TLS. Kestrel reads "true" in any letter case, and "1".
        var preferHostingUrls = builder.Configuration[WebHostDefaults.PreferHostingUrlsKey] is { } prefer
            && (string.Equals(prefer, "true", StringComparison.OrdinalIgnoreCase) || prefer == "1");
        builder.Services.TryAddSingleton(_ => SystemdSockets.FromEnvironment());
        builder.Services.AddOptions<ListenOptions>()
            .BindConfiguration(ListenOptions.Section)
            .ValidateDataAnnotations()
            .Validate(_ => !kestrelEndpoints,
                "Kestrel:Endpoints is not supported; set Listen:Url, or add a ListenStream in a drop-in of atr-webui.socket.")
            .Validate(_ => !preferHostingUrls,
                "preferHostingUrls is not supported: it would replace the HTTPS listeners with the hosting URLs.")
            .Validate(options => TryParse(options) is not null,
                "Listen:Url must be https://<loopback address or localhost>:<port>, the port not 0 for localhost (https://127.0.0.1:0 takes any free port); a non-loopback address also needs Listen:AllowNonLoopback=true.")
            .ValidateOnStart();
        // HTTP/1.0 makes the Host header optional, and the host filter passes a request without one unless told
        // otherwise: such a request would reach the pipeline whatever AllowedHosts holds.
        builder.Services.Configure<HostFilteringOptions>(options => options.AllowEmptyHosts = false);
        builder.Services.AddOptions<KestrelServerOptions>()
            .Configure<IOptions<ListenOptions>, SystemdSockets, ServerCertificate>((kestrel, listen, sockets, certificate) =>
            {
                // A response does not name the server software.
                kestrel.AddServerHeader = false;
                // HTTP/1.1 serves a small REST API and leaves HTTP/2's surface out; Kestrel's Http1 takes 1.0 too.
                kestrel.ConfigureEndpointDefaults(endpoint => endpoint.Protocols = HttpProtocols.Http1);
                var https = HttpsOnly(certificate);
                if (sockets.Handles.Count > 0)
                {
                    // As KestrelServerOptions.UseSystemd does, with TLS on each socket.
                    foreach (var handle in sockets.Handles)
                    {
                        kestrel.ListenHandle(handle, https);
                    }

                    return;
                }

                // Unparseable options fail ValidateOnStart before Kestrel binds; nothing is configured for them here.
                switch (TryParse(listen.Value))
                {
                    case (null, var port):
                        kestrel.ListenLocalhost(port, https);
                        break;
                    case ({ } address, var port):
                        kestrel.Listen(address, port, https);
                        break;
                }
            });
        return builder;
    }

    /// <summary>
    /// TLS 1.3 with the loaded certificate, whose context holds the intermediates every handshake sends, and HTTP/1.1
    /// by ALPN. A handshake callback replaces what <c>ConfigureHttpsDefaults</c> would set, so the pins live in the
    /// handshake's own options. The host's crypto policy chooses the key exchange groups, the cipher suites and the
    /// signature algorithms: .NET hands the handshake to the system OpenSSL and sets none of them.
    /// </summary>
    private static Action<KestrelListenOptions> HttpsOnly(ServerCertificate certificate) => endpoint =>
        endpoint.UseHttps(new TlsHandshakeCallbackOptions
        {
            OnConnection = _ => ValueTask.FromResult(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = certificate.Context,
                EnabledSslProtocols = SslProtocols.Tls13,
                ApplicationProtocols = [SslApplicationProtocol.Http11],
            }),
        });

    /// <summary>
    /// Returns the address and port <see cref="ListenOptions.Url"/> names, the address null for <c>localhost</c>, or
    /// null when the URL is not <c>https</c> without a path, query, fragment or user information, has a host other
    /// than <c>localhost</c> or an IP literal, names <c>localhost</c> with port 0, or names an address outside
    /// loopback without <see cref="ListenOptions.AllowNonLoopback"/>.
    /// </summary>
    internal static (IPAddress? Address, int Port)? TryParse(ListenOptions options)
    {
        if (!Uri.TryCreate(options.Url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length > 0 || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            return null;
        }

        // Kestrel binds localhost on both loopback addresses, one port for the two, and refuses port 0 there; an IP
        // literal takes port 0.
        if (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return uri.Port == 0 ? null : (null, uri.Port);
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
