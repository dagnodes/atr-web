using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ATR.Web.Platform.Access;

/// <summary>
/// The parts of a request a log line may hold. A request's path, method and headers are the client's text, and
/// a credential pasted into one of them would reach the journal with it, so a line takes each part through an
/// allowlist: the route pattern of the endpoint a request matched, which is the service's own text; one of HTTP's own
/// methods; a host name or an address. Anything else is logged as a fixed marker. The address of the client is the
/// connection's and not the client's text, and is logged as it is.
/// </summary>
internal static class LogText
{
    private const int MaxDnsName = 253;
    private const int MaxDnsLabel = 63;

    private static readonly HashSet<string> Methods = new(
        [
            HttpMethods.Get, HttpMethods.Head, HttpMethods.Post, HttpMethods.Put, HttpMethods.Delete,
            HttpMethods.Patch, HttpMethods.Options, HttpMethods.Trace, HttpMethods.Connect,
        ],
        StringComparer.Ordinal);

    private static readonly SearchValues<char> LabelAlphabet =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-");

    /// <summary>The method, when it is one of HTTP's own; any other token is the client's choice.</summary>
    public static string Method(string method) =>
        Methods.TryGetValue(method, out var known) ? known : "(another method)";

    /// <summary>The route pattern of the endpoint a request matched, such as <c>/api/reports/{name}</c>, in place
    /// of the path, which may hold a credential: an API key sent as a path segment matches a pattern's parameter
    /// or no endpoint, and neither puts the key in the line.</summary>
    public static string Route(Endpoint? endpoint) =>
        (endpoint as RouteEndpoint)?.RoutePattern.RawText is { Length: > 0 } pattern ? pattern : "(no endpoint)";

    /// <summary>A <c>Host</c> value when it is a DNS name or an address, with a port or without. A label of a DNS
    /// name holds 63 characters at most, and the secret of an API key is 64 without a dot, so a key does not
    /// pass.</summary>
    public static string Host(string value) =>
        value.Length == 0 ? "(none)" : IsHost(value) ? value : "(not a host name)";

    /// <summary>An <c>Origin</c> value when it is <c>null</c> or an <c>http</c> or <c>https</c> origin whose host
    /// passes <see cref="Host"/>.</summary>
    public static string Origin(string value)
    {
        if (value.Length == 0)
        {
            return "(none)";
        }

        var host = value.StartsWith("https://", StringComparison.Ordinal) ? value.AsSpan(8)
            : value.StartsWith("http://", StringComparison.Ordinal) ? value.AsSpan(7)
            : default;
        return value == "null" || IsHost(host) ? value : "(not an origin)";
    }

    /// <summary>The address the client connected from, in the form a firewall logs it: an IPv4 client of an IPv6 socket
    /// has its IPv4 address. A Unix socket's client has none.</summary>
    public static string ClientAddress(IPAddress? address) => address switch
    {
        null => "(no address)",
        { IsIPv4MappedToIPv6: true } => address.MapToIPv4().ToString(),
        _ => address.ToString(),
    };

    private static bool IsHost(ReadOnlySpan<char> value)
    {
        ReadOnlySpan<char> port;
        if (value.StartsWith('['))
        {
            var close = value.IndexOf(']');
            if (close < 0 || !IPAddress.TryParse(value[1..close], out var address)
                || address.AddressFamily != AddressFamily.InterNetworkV6)
            {
                return false;
            }

            port = value[(close + 1)..];
        }
        else
        {
            var colon = value.IndexOf(':');
            port = colon < 0 ? [] : value[colon..];
            if (!IsDnsName(colon < 0 ? value : value[..colon]))
            {
                return false;
            }
        }

        // The port, when there is one, is a colon and 1 to 5 digits.
        return port.Length == 0
            || (port[0] == ':' && port.Length is > 1 and <= 6 && ushort.TryParse(port[1..], NumberStyles.None,
                CultureInfo.InvariantCulture, out _));
    }

    private static bool IsDnsName(ReadOnlySpan<char> name)
    {
        if (name.Length is 0 or > MaxDnsName)
        {
            return false;
        }

        foreach (var range in name.Split('.'))
        {
            var label = name[range];
            if (label.Length is 0 or > MaxDnsLabel || label.ContainsAnyExcept(LabelAlphabet))
            {
                return false;
            }
        }

        return true;
    }
}
