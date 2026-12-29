using ATR.Web.Platform.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace ATR.Web.Platform.Access;

/// <summary>
/// Writes one event for a request when it has ended: the method, the route, the status, the time it took and the
/// client's address, with the error's code, its trace id and its exception where it failed. No other line reports the
/// answer of a request, so a refusal is one event and not two.
/// <list type="table">
/// <listheader><term>Answer</term><description>Level</description></listheader>
/// <item><term>a status of 500 or more</term><description>Error</description></item>
/// <item><term>another refusal under <c>/api</c></term><description>Warning</description></item>
/// <item><term>a success under <c>/api</c></term><description>Information</description></item>
/// <item><term><c>/up</c> and the client's files</term><description>Debug</description></item>
/// </list>
/// Not every request has an event, at any level: a refusal that another line reports at a bounded rate has none (the
/// host check's, which answers ahead of this, a key's past its budget, and one without a place among the requests
/// answered at one time), and of the requests without an accepted credential a bounded number has one, with a separate
/// bound for server errors (<see cref="UnauthenticatedRequestLogLimiter"/>). A sign-out counts as such a request even with
/// a session, since the gate does not read its cookie.
/// </summary>
internal sealed partial class RequestLog(UnauthenticatedRequestLogLimiter limiter, TimeProvider time,
    ILogger<RequestLog> logger)
{
    public async Task RunAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var outcome = new RequestOutcome(limiter);
        context.Features.Set(outcome);
        var startedAt = time.GetTimestamp();
        var completed = false;
        try
        {
            await next(context).ConfigureAwait(false);
            completed = true;
        }
        finally
        {
            Write(context, outcome, time.GetElapsedTime(startedAt), completed);
        }
    }

    /// <summary><paramref name="completed"/> is false where an exception left the pipeline, which the error handling
    /// lets through once an answer has begun: the server closes the connection then and logs the exception.</summary>
    private void Write(HttpContext context, RequestOutcome outcome, TimeSpan elapsed, bool completed)
    {
        if (outcome.IsEventSuppressed)
        {
            return;
        }

        var endpoint = EnvelopeErrorWriter.EndpointOf(context);
        var statusCode = context.Response.StatusCode;
        var isRequestAborted = context.RequestAborted.IsCancellationRequested;
        // Without an error the status says nothing about such a request: it is 200 where no answer was written.
        var isIncomplete = outcome.ErrorCode is null && (isRequestAborted || !completed);
        var level = GetLogLevel(isIncomplete ? null : statusCode, AccessGate.IsGated(context.Request, endpoint));
        if (isIncomplete && !isRequestAborted)
        {
            level = LogLevel.Error;
        }

        if (!logger.IsEnabled(level)
            || !(level == LogLevel.Error ? outcome.ShouldLogServerError() : outcome.ShouldLogRequest()))
        {
            return;
        }

        var method = LogText.Method(context.Request.Method);
        var route = LogText.Route(endpoint);
        var client = LogText.ClientAddress(context.Connection.RemoteIpAddress);
        var elapsedMs = Math.Round(elapsed.TotalMilliseconds, 1);
        if (isIncomplete)
        {
            LogIncomplete(logger, level, method, route, client, elapsedMs);
        }
        else if (outcome is { ErrorCode: { } errorCode, TraceId: { } traceId })
        {
            LogFailed(logger, level, outcome.Exception, method, route, statusCode, errorCode, elapsedMs, client, traceId);
        }
        else
        {
            LogAnswered(logger, level, method, route, statusCode, elapsedMs, client);
        }
    }

    private static LogLevel GetLogLevel(int? statusCode, bool isApi) => (statusCode, isApi) switch
    {
        ( >= StatusCodes.Status500InternalServerError, _) => LogLevel.Error,
        (_, false) => LogLevel.Debug,
        ( >= StatusCodes.Status400BadRequest, true) => LogLevel.Warning,
        _ => LogLevel.Information,
    };

    [LoggerMessage(Message = "{Method} {Route} returned {StatusCode} in {ElapsedMs} ms to {ClientAddress}")]
    private static partial void LogAnswered(ILogger logger, LogLevel level, string method, string route, int statusCode,
        double elapsedMs, string clientAddress);

    [LoggerMessage(Message = "{Method} {Route} returned {StatusCode} {ErrorCode} in {ElapsedMs} ms to {ClientAddress}, "
        + "trace {TraceId}")]
    private static partial void LogFailed(ILogger logger, LogLevel level, Exception? exception, string method,
        string route, int statusCode, string errorCode, double elapsedMs, string clientAddress, string traceId);

    [LoggerMessage(Message = "{Method} {Route}: the connection to {ClientAddress} closed after {ElapsedMs} ms, before "
        + "the request had ended")]
    private static partial void LogIncomplete(ILogger logger, LogLevel level, string method, string route,
        string clientAddress, double elapsedMs);
}
