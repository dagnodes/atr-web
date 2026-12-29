using Microsoft.AspNetCore.Http;

namespace ATR.Web.Platform.Access;

/// <summary>
/// What the pipeline learns about one request for its event in the log (<see cref="RequestLog"/>), kept in the
/// request's features: the error it was answered with, and whether its lines are written.
/// </summary>
internal sealed class RequestOutcome(UnauthenticatedRequestLogLimiter limiter)
{
    private bool? _isLogged;

    public string? ErrorCode { get; private set; }

    /// <summary>The <c>traceId</c> of the error's <c>meta</c>, which finds the event.</summary>
    public string? TraceId { get; private set; }

    public Exception? Exception { get; private set; }

    /// <summary>True for a refusal that another line reports at a bounded rate, perhaps one that an earlier request
    /// wrote.</summary>
    public bool IsEventSuppressed { get; private set; }

    /// <summary>The outcome of <paramref name="context"/>'s request; null outside the pipeline of
    /// <see cref="RequestLog"/>.</summary>
    public static RequestOutcome? Get(HttpContext context) => context.Features.Get<RequestOutcome>();

    /// <summary>True when the request's lines may be written. The first call decides, and takes one request from the
    /// limit where the request has no accepted credential; so a request has all of these lines or none.</summary>
    public bool ShouldLogRequest() => _isLogged ??= limiter.TryTakeRequest();

    /// <summary>True when the event of a request that ended in a server error may be written: it does not depend on what
    /// other requests took from the limit of <see cref="ShouldLogRequest"/>, and has a limit of its own.</summary>
    public bool ShouldLogServerError() => _isLogged == true || limiter.TryTakeServerError();

    /// <summary>The request's lines are written whatever the others wrote: its number is bounded already, by the
    /// budget of the key it was accepted with or by the limit on refused keys.</summary>
    public void AlwaysLogRequest() => _isLogged = true;

    public void Fail(string errorCode, string traceId, Exception? exception)
    {
        ErrorCode = errorCode;
        TraceId = traceId;
        Exception = exception;
    }

    public void SuppressEvent() => IsEventSuppressed = true;
}
