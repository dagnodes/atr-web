using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using ATR.Web.Platform.Access;
using ATR.Web.Platform.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using KestrelListenOptions = Microsoft.AspNetCore.Server.Kestrel.Core.ListenOptions;

namespace ATR.Web.Platform.Configure;

/// <summary>Configuration section <c>Listen</c>.</summary>
internal sealed class ListenOptions
{
    public const string Section = "Listen";

    /// <summary><c>https://</c>, a loopback IP literal or <c>localhost</c>, and a port (443 when absent). The service
    /// binds it when systemd passes no socket.</summary>
    [Required]
    public string Url { get; set; } = "";

    /// <summary>Accepts an address outside loopback in <see cref="Url"/>. Report bodies describe the host's security
    /// posture, and such an address is the operator's to qualify (docs/https-and-certificates.md), so this is off by
    /// default.</summary>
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

public static class Listen
{
    /// <summary>The connections served at one time; one more is closed as it is accepted. A browser holds up to six
    /// for a host name and a script one or a few, on a service that one host's operators read.</summary>
    public const int MaxConnections = 100;

    /// <summary>The request line: the longest of the API is a page of records with its filter, its snapshot and
    /// a cursor of at most 256 characters, under 400 bytes.</summary>
    public const int MaxRequestLineBytes = 2048;

    /// <summary>All header lines of a request together: a browser's, with the session cookie, are under 2 KiB.</summary>
    public const int MaxRequestHeaderBytes = 8192;

    public const int MaxRequestHeaders = 50;

    /// <summary>What Kestrel buffers of a connection's input before the application reads it; it holds the request
    /// line and the headers.</summary>
    public const int MaxRequestBufferBytes = 16384;

    /// <summary>A connection has this long for its TLS handshake, and then for each request's headers.</summary>
    public static readonly TimeSpan HeadersTimeout = TimeSpan.FromSeconds(10);

    /// <summary>An idle connection is kept past one refresh tick of the client (60 s), so an open page reads again
    /// without a new handshake, and is closed before a second tick.</summary>
    public static readonly TimeSpan KeepAliveTimeout = TimeSpan.FromSeconds(90);

    /// <summary>The rate a client takes an answer at, or its connection is closed: a quarter of 1 Mbit/s, so
    /// a mobile line at megabit speeds reads the largest answer, and a client that stopped reading does not keep
    /// the answer in memory and its place among the requests answered at one time (<c>ConcurrencyLimit</c>).
    /// Kestrel gives one write of n bytes the longer of n at this rate and
    /// <see cref="MinResponseGracePeriod"/>; a success, which is written in parts, has
    /// <see cref="GetResponseSendTimeout"/> of its whole length (<c>WholeEnvelopeResult</c>).</summary>
    public const int MinResponseBytesPerSecond = 32 * 1024;

    /// <summary>What an answer has at the least, whatever its size, which is the time of 960 KiB at the rate:
    /// a line that loses its signal for some seconds keeps a shorter answer.</summary>
    public static readonly TimeSpan MinResponseGracePeriod = TimeSpan.FromSeconds(30);

    /// <summary>The time an answer of <paramref name="bytes"/> bytes has to be sent: its length at
    /// <see cref="MinResponseBytesPerSecond"/>, and <see cref="MinResponseGracePeriod"/> at the least.</summary>
    public static TimeSpan GetResponseSendTimeout(long bytes)
    {
        var transferDuration = TimeSpan.FromSeconds((double)bytes / MinResponseBytesPerSecond);
        return transferDuration > MinResponseGracePeriod ? transferDuration : MinResponseGracePeriod;
    }

    /// <summary>
    /// Makes Kestrel's endpoints every socket systemd passes (the host's socket unit, with the addresses its drop-ins
    /// add), or, without one, the address <c>Listen:Url</c> names, which is validated on start either way. An endpoint
    /// configured through Kestrel itself would listen beside them without this check, so a <c>Kestrel:Endpoints</c>
    /// section fails validation; an endpoint configured in code replaces <c>Urls</c> and <c>ASPNETCORE_URLS</c>.
    /// Every endpoint speaks HTTPS alone, with TLS 1.3 and HTTP/1.1: those are the code's, not settings, so no
    /// configuration loosens them. A request in clear text fails the TLS handshake; no listener redirects it.
    /// The server's limits are the code's too (<see cref="SetLimits"/>).
    /// <para>
    /// No proxy stands in front of the service, so the client's address and the scheme are the connection's. The
    /// framework reads them from <c>X-Forwarded-For</c> and <c>X-Forwarded-Proto</c> instead when
    /// <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c> is true, and with that switch from any client, since it drops its
    /// own limit to loopback proxies: a start with that setting is refused.
    /// </para>
    /// <para><paramref name="unsupportedKestrelEndpointsHint"/> ends the message of a start with a
    /// <c>Kestrel:Endpoints</c> section: the caller's sentence on how the installed service is given another
    /// address.</para>
    /// </summary>
    public static WebApplicationBuilder AddListen(this WebApplicationBuilder builder,
        string unsupportedKestrelEndpointsHint)
    {
        ArgumentNullException.ThrowIfNull(unsupportedKestrelEndpointsHint);
        var kestrelEndpoints = builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().Any();
        // preferHostingUrls makes Kestrel bind the hosting URLs (urls, ASPNETCORE_URLS) in place of the endpoints
        // configured below, without TLS. Kestrel reads "true" in any letter case, and "1".
        var preferHostingUrls = builder.Configuration[WebHostDefaults.PreferHostingUrlsKey] is { } prefer
            && (string.Equals(prefer, "true", StringComparison.OrdinalIgnoreCase) || prefer == "1");
        // The key ASPNETCORE_FORWARDEDHEADERS_ENABLED has in the configuration; the web defaults compare it with
        // "true" in any letter case.
        var forwardedHeaders = string.Equals(builder.Configuration["ForwardedHeaders_Enabled"], "true",
            StringComparison.OrdinalIgnoreCase);
        builder.Services.TryAddSingleton(_ => SystemdSockets.FromEnvironment());
        builder.Services.AddOptions<ListenOptions>()
            .BindConfiguration(ListenOptions.Section)
            .ValidateDataAnnotations()
            .Validate(_ => !kestrelEndpoints,
                $"Kestrel:Endpoints is not supported: set Listen:Url. {unsupportedKestrelEndpointsHint}")
            .Validate(_ => !preferHostingUrls,
                "preferHostingUrls is not supported: it would replace the HTTPS listeners with the hosting URLs.")
            .Validate(_ => !forwardedHeaders,
                "ASPNETCORE_FORWARDEDHEADERS_ENABLED=true is not supported: no proxy stands in front of the service, and a client's address and scheme would be read from headers any client can send.")
            .Validate(options => TryParse(options, out _, out _),
                "Listen:Url must be https://<loopback address or localhost>:<port>, the port not 0 for localhost (https://127.0.0.1:0 takes any free port); a non-loopback address also needs Listen:AllowNonLoopback=true.")
            .ValidateOnStart();
        builder.Services.AddOptions<KestrelServerOptions>()
            .Configure<IOptions<ListenOptions>, SystemdSockets, ServerCertificate>((kestrel, listen, sockets, certificate) =>
            {
                // A response does not name the server software.
                kestrel.AddServerHeader = false;
                SetLimits(kestrel.Limits);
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
                if (!TryParse(listen.Value, out var address, out var port))
                {
                    return;
                }

                if (address is null)
                {
                    kestrel.ListenLocalhost(port, https);
                }
                else
                {
                    kestrel.Listen(address, port, https);
                }
            });
        return builder;
    }

    /// <summary>
    /// Sizes the server's limits to this API, in place of defaults sized for any application: they are what bounds
    /// a request that carries no credential, the client's files and <c>/up</c>, which no quota counts. They are not
    /// settings, and Kestrel binds no <c>Kestrel:Limits</c> section by itself. They bound what one client takes;
    /// they do not keep the service available to another while a local process fills the connections.
    /// </summary>
    internal static void SetLimits(KestrelServerLimits limits)
    {
        limits.MaxConcurrentConnections = MaxConnections;
        // The API has no WebSocket and no other upgrade.
        limits.MaxConcurrentUpgradedConnections = 0;
        // The sign-in's body is the one body the API reads, and that endpoint states the same limit for itself.
        limits.MaxRequestBodySize = SessionEndpoints.MaxSignInBodyLength;
        limits.MaxRequestLineSize = MaxRequestLineBytes;
        limits.MaxRequestHeadersTotalSize = MaxRequestHeaderBytes;
        limits.MaxRequestHeaderCount = MaxRequestHeaders;
        limits.MaxRequestBufferSize = MaxRequestBufferBytes;
        limits.RequestHeadersTimeout = HeadersTimeout;
        limits.KeepAliveTimeout = KeepAliveTimeout;
        limits.MinResponseDataRate = new MinDataRate(MinResponseBytesPerSecond, MinResponseGracePeriod);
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
            HandshakeTimeout = HeadersTimeout,
            OnConnection = _ => ValueTask.FromResult(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = certificate.Context,
                EnabledSslProtocols = SslProtocols.Tls13,
                ApplicationProtocols = [SslApplicationProtocol.Http11],
            }),
        });

    /// <summary>
    /// Reads the address and port <see cref="ListenOptions.Url"/> names, the address null for <c>localhost</c>. False
    /// when the URL is not <c>https</c> without a path, query, fragment or user information, has a host other than
    /// <c>localhost</c> or an IP literal, names <c>localhost</c> with port 0, or names an address outside loopback
    /// without <see cref="ListenOptions.AllowNonLoopback"/>; the address is then null and the port 0.
    /// </summary>
    internal static bool TryParse(ListenOptions options, out IPAddress? address, out int port)
    {
        address = null;
        port = 0;
        if (!Uri.TryCreate(options.Url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length > 0 || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            return false;
        }

        // Kestrel binds localhost on both loopback addresses, one port for the two, and refuses port 0 there; an IP
        // literal takes port 0.
        if (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            port = uri.Port;
            return port != 0;
        }

        if (!IPAddress.TryParse(uri.DnsSafeHost, out var named)
            || !(IPAddress.IsLoopback(named) || options.AllowNonLoopback))
        {
            return false;
        }

        address = named;
        port = uri.Port;
        return true;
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
