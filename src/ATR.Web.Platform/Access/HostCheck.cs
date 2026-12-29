using System.Net;
using System.Net.Sockets;
using ATR.Web.Platform.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace ATR.Web.Platform.Access;

/// <summary>
/// Refuses a request whose <c>Host</c> is not a name of <c>AllowedHosts</c>, a request without a <c>Host</c>
/// included, which HTTP/1.0 permits: a page of another site that resolves its own name to this address does not reach
/// the service under that name. The names are the ones the start compared with the certificate
/// (<see cref="TlsHostPolicy"/>), taken one by one without a wildcard, so the comparison is of the whole name,
/// without the port and without regard to letter case. A request's <c>Host</c> holds an IPv6 address in brackets;
/// <c>AllowedHosts</c> may hold it with or without them, as the start check reads both.
/// The refusal is a 400 <c>ErrorResponse</c> on every path, with <c>Cache-Control: no-store</c>. The framework's own
/// host filter runs ahead of the application's pipeline and answers with a page of its own, so the host does not
/// register it (<c>Configure/Hosts.cs</c>).
/// <para>
/// A refusal needs no credential and no quota counts it, so its log is bounded here: the first refusal writes
/// a line, and after it one refusal in <see cref="LogInterval"/> does, with the number refused without a line in
/// between. The count of a burst's tail is written with the next refusal, whenever that is.
/// </para>
/// </summary>
public sealed partial class HostCheck(TlsHostPolicy policy, TimeProvider time, ILogger<HostCheck> logger)
{
    public static readonly TimeSpan LogInterval = TimeSpan.FromMinutes(1);

    private readonly HashSet<string> _allowed = new(policy.AllowedHosts.Select(Bracketed), StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();

    // The monotonic time of the last line, and the refusals since it that wrote none.
    private long _loggedAt;
    private bool _logged;
    private long _unreported;

    /// <summary>True when <paramref name="host"/> is a name the service answers under.</summary>
    public bool Answers(HostString host) => host.HasValue && _allowed.Contains(host.Host);

    /// <summary>Returns true when the request may go on. Otherwise the refusal has been written.</summary>
    public async Task<bool> AllowAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var host = context.Request.Host;
        if (Answers(host))
        {
            return true;
        }

        if (TakeLogLine(out var unreported))
        {
            // Routing has not run, so the line has no route to name in place of the path, which is the client's.
            // No other line reports the request, so this one has the client's address.
            LogRefused(logger, LogText.Method(context.Request.Method),
                LogText.ClientAddress(context.Connection.RemoteIpAddress), LogText.Host(host.Value ?? ""), unreported);
        }

        // The security headers' no-store is for /api alone; the refusal is not to be kept on any path.
        context.Response.Headers.CacheControl = "no-store";
        await EnvelopeErrorResult.InvalidHost().ExecuteAsync(context).ConfigureAwait(false);
        return false;
    }

    private static string Bracketed(string host) =>
        !host.StartsWith('[') && IPAddress.TryParse(host, out var address)
        && address.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{host}]"
            : host;

    /// <summary>True when this refusal writes the line, with the number of refusals since the last line that wrote
    /// none.</summary>
    private bool TakeLogLine(out long unreported)
    {
        lock (_lock)
        {
            var now = time.GetTimestamp();
            if (_logged && time.GetElapsedTime(_loggedAt, now) < LogInterval)
            {
                _unreported++;
                unreported = 0;
                return false;
            }

            unreported = _unreported;
            _unreported = 0;
            _logged = true;
            _loggedAt = now;
            return true;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A {Method} request from {ClientAddress} was refused: its "
        + "Host is {Host}, which AllowedHosts does not hold; {Unreported} more such requests were refused since the last line of this kind")]
    private static partial void LogRefused(ILogger logger, string method, string clientAddress, string host,
        long unreported);
}
