using ATR.WebUI.ServiceInterface.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace ATR.WebUI.ServiceInterface.Access;

/// <summary>
/// Refuses a request whose <c>Host</c> is not a name of <c>AllowedHosts</c>, a request without a <c>Host</c>
/// included, which HTTP/1.0 permits: a page of another site that resolves its own name to this address does not reach
/// the service under that name. The names are the ones the start compared with the certificate
/// (<see cref="TlsHostPolicy"/>), taken one by one without a wildcard, so the comparison is of the whole name,
/// without the port and without regard to letter case; an IPv6 address is written in brackets on both sides.
/// The refusal is a 400 <c>ErrorResponse</c> on every path, with <c>Cache-Control: no-store</c>. The framework's own
/// host filter runs ahead of the application's pipeline and answers with a page of its own, so the host does not
/// register it (<c>Configure/Hosts.cs</c>).
/// </summary>
public sealed partial class HostCheck(TlsHostPolicy policy, ILogger<HostCheck> logger)
{
    private readonly HashSet<string> _allowed = new(policy.AllowedHosts, StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns true when the request may go on. Otherwise the refusal has been written.</summary>
    public async Task<bool> AllowAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var host = context.Request.Host;
        if (host.HasValue && _allowed.Contains(host.Host))
        {
            return true;
        }

        LogRefused(logger, context.Request.Method, context.Request.Path, LogText.Printable(host.Value ?? ""));
        // The security headers' no-store is for /api alone; the refusal is not to be kept on any path.
        context.Response.Headers.CacheControl = "no-store";
        await EnvelopeErrorResult.InvalidHost().ExecuteAsync(context).ConfigureAwait(false);
        return false;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Method} {Path} refused: its Host is {Host}, which AllowedHosts does not hold")]
    private static partial void LogRefused(ILogger logger, string method, PathString path, string host);
}
