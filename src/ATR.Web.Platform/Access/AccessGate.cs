using ATR.Web.Platform.Endpoints;
using ATR.Web.Platform.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ATR.Web.Platform.Access;

/// <summary>
/// Decides whether a request reaches an <c>/api</c> endpoint. A request is the gate's when its path lies under
/// <c>/api</c> or the endpoint it matched declares an envelope; <c>/up</c> and the client's files carry no report data
/// and pass. For a gated request, in this order:
/// <list type="number">
/// <item>a method other than GET needs an <c>Origin</c> equal to the request's own origin, and a
/// <c>Sec-Fetch-Site</c> of <c>same-origin</c> when the browser sends one, or it is a 403: no other site's page
/// signs a browser in or out;</item>
/// <item>an endpoint marked <see cref="AnonymousAccessMetadata"/> passes;</item>
/// <item>an <c>X-Api-Key</c> header decides alone when present: 200 for a key of the key file, 401 otherwise, 429
/// while <see cref="FailedAttempts"/> refuses checks;</item>
/// <item>the session cookie passes on the session host (<see cref="BrowserSessionOptions.Host"/>) while its token
/// is signed by the session key, names a key of the key file by prefix and by <see cref="ApiKeyEntry.Id"/>, and is
/// inside both lifetimes; past half the idle timeout the response renews it;</item>
/// <item>everything else is a 401.</item>
/// </list>
/// A request that passes with a key or a session takes one request from that key's budget
/// (<see cref="RequestQuota"/>), an unknown route included, and is a 429 <c>QuotaExceeded</c> when the budget holds
/// none; that answer does not renew a session. A request without a credential, a refused key and the sign-out spend
/// no budget. A key past its budget writes one log line a minute, not one for each refused request.
/// A refusal is written as the endpoint's envelope. Log lines name a key by its prefix and never hold a key or
/// a cookie.
/// </summary>
public sealed partial class AccessGate(ApiKeyStore keys, SessionTokens tokens, FailedAttempts failures,
    RequestQuota quota, IOptions<BrowserSessionOptions> options, TimeProvider time, ILogger<AccessGate> logger)
{
    public const string ApiKeyHeader = "X-Api-Key";

    /// <summary>The <c>__Host-</c> prefix makes a browser accept the cookie only with <c>Secure</c>, <c>Path=/</c>
    /// and no <c>Domain</c>, so it is sent to this host name alone and not to another service on 127.0.0.1.</summary>
    public const string SessionCookie = "__Host-atr-session";

    // A token may be dated this far after now: a clock that steps back by less does not sign a browser out.
    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(1);

    private readonly string _sessionHost = options.Value.Host;
    private readonly TimeSpan _idleTimeout = TimeSpan.FromDays(options.Value.IdleTimeoutDays);
    private readonly TimeSpan _absoluteLifetime = TimeSpan.FromDays(options.Value.AbsoluteLifetimeDays);

    // 1 from the first check the limit refuses until a check begins again, so a flood of refused checks writes one
    // log line for each time the limit is reached and not one for each request.
    private int _limitLogged;

    /// <summary>Returns true when the request may go on. Otherwise the refusal has been written.</summary>
    public async Task<bool> AllowAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var request = context.Request;
        var endpoint = context.GetEndpoint();
        if (!IsGated(request, endpoint))
        {
            return true;
        }

        if (!HttpMethods.IsGet(request.Method) && !IsSameOrigin(request))
        {
            if (ShouldLogRequest(context))
            {
                Log.OriginRefused(logger, LogText.Method(request.Method), LogText.Route(endpoint),
                    LogText.Origin(request.Headers.Origin.ToString()));
            }

            return await RefuseAsync(context, EnvelopeErrorResult.Forbidden(
                "A request that is not a GET needs this service's own origin in its Origin header.")).ConfigureAwait(false);
        }

        if (AllowsAnonymousAccess(endpoint))
        {
            return true;
        }

        var header = request.Headers[ApiKeyHeader];
        if (header.Count > 0)
        {
            // Two headers are not a key; the joined value fails the check as any other text does.
            var (key, refusal) = CheckKey(context, header.ToString());
            return key is not null || await RefuseAsync(context, refusal!).ConfigureAwait(false);
        }

        // A cookie that arrives under another host name was not set by this service for that name.
        if (!IsSessionHost(request) || !request.Cookies.TryGetValue(SessionCookie, out var token))
        {
            return await RefuseAsync(context, EnvelopeErrorResult.Unauthorized(
                "This request needs an API key in X-Api-Key, or a session.")).ConfigureAwait(false);
        }

        var now = time.GetUtcNow();
        var sessionKey = tokens.TryRead(token, out var ticket) ? keys.FindByPrefix(ticket.KeyPrefix) : null;
        var reason = ticket is null ? "not a token of this service"
            : sessionKey?.Id != ticket.KeyId ? "its API key is no longer in the key file"
            : !IsLive(ticket, now) ? "past its lifetime"
            : null;
        if (reason is not null)
        {
            // The refusal leaves the cookie alone: a response to an older request can arrive after a new sign-in,
            // and a Set-Cookie on it would remove the cookie that sign-in set.
            if (ShouldLogRequest(context))
            {
                Log.SessionRefused(logger, reason, ticket?.KeyPrefix ?? "none");
            }

            return await RefuseAsync(context, EnvelopeErrorResult.Unauthorized(
                "The session has ended; enter the API key again.")).ConfigureAwait(false);
        }

        RequestOutcome.Get(context)?.AlwaysLogRequest();

        // Before the renewal, so a request the budget refuses does not keep a session alive.
        if (Charge(sessionKey!) is { } throttled)
        {
            return await RefuseAsync(context, throttled).ConfigureAwait(false);
        }

        if (now - ticket!.IssuedAt > _idleTimeout / 2)
        {
            AppendCookie(context, ticket with { IssuedAt = now }, now);
        }

        return true;
    }

    /// <summary>True for a request that <see cref="AllowAsync"/> lets through under an API key or a session
    /// alone: one of the gate's that did not match an endpoint marked <see cref="AnonymousAccessMetadata"/>.
    /// After the gate allowed a request, this says that it carries an accepted credential.</summary>
    public static bool RequiresCredential(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var endpoint = context.GetEndpoint();
        return IsGated(context.Request, endpoint) && !AllowsAnonymousAccess(endpoint);
    }

    /// <summary>True for a request the gate decides about.</summary>
    internal static bool IsGated(HttpRequest request, Endpoint? endpoint) =>
        request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
        || endpoint?.Metadata.GetMetadata<EnvelopeMetadata>() is not null;

    private static bool AllowsAnonymousAccess(Endpoint? endpoint) =>
        endpoint?.Metadata.GetMetadata<AnonymousAccessMetadata>() is not null;

    /// <summary>
    /// Checks a presented key and takes one request from its budget. Returns its entry, or the refusal to write: 429
    /// while failed checks have reached their limit, in which case the key is not looked at, 401 for a key the key
    /// file does not hold, and 429 <c>QuotaExceeded</c> for a key of the file whose budget holds no request.
    /// A request whose key was looked at keeps its lines in the log: <see cref="FailedAttempts"/> bounds the number of
    /// refused keys, and the budget the number of accepted ones.
    /// </summary>
    public (ApiKeyEntry? Key, EnvelopeErrorResult? Refusal) CheckKey(HttpContext context, string? presented)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!failures.TryBegin(out var attempt, out var wait))
        {
            if (Interlocked.Exchange(ref _limitLogged, 1) == 0)
            {
                Log.KeyNotChecked(logger, FailedAttempts.Limit);
            }

            return (null, EnvelopeErrorResult.TooManyRequests(
                "Too many API keys were refused; no key is checked until the time in Retry-After has passed.", wait));
        }

        Volatile.Write(ref _limitLogged, 0);
        RequestOutcome.Get(context)?.AlwaysLogRequest();

        if (keys.Find(presented) is not { } key)
        {
            Log.KeyRefused(logger, ApiKeyStore.PrefixOf(presented) ?? "malformed");
            return (null, EnvelopeErrorResult.Unauthorized("The API key is not valid."));
        }

        failures.Succeeded(attempt);
        return Charge(key) is { } throttled ? (null, throttled) : (key, null);
    }

    /// <summary>Takes one request from the budget of <paramref name="key"/>. Returns null, or the 429 to write when
    /// the budget holds none; a key past its budget is logged once a minute, not once for each refused
    /// request.</summary>
    private EnvelopeErrorResult? Charge(ApiKeyEntry key)
    {
        if (quota.TryTake(key.Id, out var wait, out var report))
        {
            return null;
        }

        if (report)
        {
            Log.QuotaReached(logger, key.Name, key.Prefix, quota.Limit);
        }

        return EnvelopeErrorResult.QuotaExceeded(wait);
    }

    /// <summary>
    /// True when the request's <c>Host</c> names the session host. The sign-in sets the cookie only then, since
    /// a browser scopes a cookie to the host name it was set under and sends it to every port of that name.
    /// </summary>
    public bool IsSessionHost(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return string.Equals(request.Host.Host, _sessionHost, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The 403 of a sign-in under another host name. Its error code and <c>meta.sessionHost</c> name the
    /// session host, which is configuration and not a secret, so the key page can say where to sign in.</summary>
    public EnvelopeErrorResult RefuseOtherHost(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ShouldLogRequest(request.HttpContext))
        {
            Log.HostRefused(logger, LogText.Host(request.Host.Host), _sessionHost);
        }

        return EnvelopeErrorResult.WrongSessionHost(_sessionHost);
    }

    /// <summary>Starts a session for <paramref name="key"/> on the response and returns when it ends at the
    /// latest.</summary>
    public DateTimeOffset SignIn(HttpContext context, ApiKeyEntry key)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(key);
        var now = time.GetUtcNow();
        var ticket = new SessionTicket(key.Prefix, key.Id, now, now);
        AppendCookie(context, ticket, now);
        Log.SignedIn(logger, key.Name, key.Prefix);
        return DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds()) + _absoluteLifetime;
    }

    /// <summary>
    /// Expires the session cookie on the response, which removes it from the browser that receives the response
    /// and does not end the session: the token stays valid until its lifetime ends, since the service does not
    /// keep a list of sessions, which would be a file to write. A renewal answered after this response sets the
    /// cookie again.
    /// </summary>
    public static void ExpireCookie(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Response.Cookies.Delete(SessionCookie, CookieAttributes());
    }

    /// <summary>False for a request without an accepted credential once the log has its number of them
    /// (<see cref="UnauthenticatedRequestLogLimiter"/>).</summary>
    private static bool ShouldLogRequest(HttpContext context) =>
        RequestOutcome.Get(context)?.ShouldLogRequest() ?? true;

    private bool IsLive(SessionTicket ticket, DateTimeOffset now) =>
        ticket.IssuedAt <= now + ClockSkew && now - ticket.IssuedAt < _idleTimeout && now - ticket.SignedInAt < _absoluteLifetime;

    private void AppendCookie(HttpContext context, SessionTicket ticket, DateTimeOffset now)
    {
        var attributes = CookieAttributes();
        // The browser drops the cookie when the session would end unused, and never later than the absolute end.
        var untilAbsoluteEnd = ticket.SignedInAt + _absoluteLifetime - now;
        attributes.MaxAge = untilAbsoluteEnd < _idleTimeout ? untilAbsoluteEnd : _idleTimeout;
        context.Response.Cookies.Append(SessionCookie, tokens.Write(ticket), attributes);
    }

    // HttpOnly keeps the token from page scripts; SameSite=Strict keeps the cookie off every cross-site request.
    private static CookieOptions CookieAttributes() => new()
    {
        Path = "/",
        Secure = true,
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        IsEssential = true,
    };

    private static bool IsSameOrigin(HttpRequest request)
    {
        var origin = request.Headers.Origin;
        if (origin.Count != 1
            || !string.Equals(origin[0], request.Scheme + "://" + request.Host.Value, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var site = request.Headers["Sec-Fetch-Site"];
        return site.Count == 0 || (site.Count == 1 && site[0] == "same-origin");
    }

    private static async Task<bool> RefuseAsync(HttpContext context, EnvelopeErrorResult refusal)
    {
        await refusal.ExecuteAsync(context).ConfigureAwait(false);
        return false;
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Session started with API key {Name}, prefix {Prefix}")]
        public static partial void SignedIn(ILogger logger, string name, string prefix);

        [LoggerMessage(Level = LogLevel.Warning, Message = "API key refused, prefix {Prefix}")]
        public static partial void KeyRefused(ILogger logger, string prefix);

        [LoggerMessage(Level = LogLevel.Warning,
            Message = "API keys are not checked: {Limit} keys were refused within a minute")]
        public static partial void KeyNotChecked(ILogger logger, int limit);

        [LoggerMessage(Level = LogLevel.Warning, Message = "API key {Name}, prefix {Prefix}, is past its budget of "
            + "{Limit} requests a minute; a request is refused until one is back, and this line is written once a "
            + "minute while that goes on")]
        public static partial void QuotaReached(ILogger logger, string name, string prefix, int limit);

        [LoggerMessage(Level = LogLevel.Information, Message = "Session refused: {Reason}; key prefix {Prefix}")]
        public static partial void SessionRefused(ILogger logger, string reason, string prefix);

        [LoggerMessage(Level = LogLevel.Warning,
            Message = "Sign-in refused under the host name {Host}; sessions belong to {SessionHost}")]
        public static partial void HostRefused(ILogger logger, string host, string sessionHost);

        [LoggerMessage(Level = LogLevel.Warning, Message = "{Method} {Route} refused: its Origin is {Origin}")]
        public static partial void OriginRefused(ILogger logger, string method, string route, string origin);
    }
}
