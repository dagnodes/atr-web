using ATR.Web.PlatformModel.Types;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;

namespace ATR.Web.Platform.Errors;

/// <summary>
/// The typed result of an expected failure: a rejected query parameter, an unknown report, or a request the access
/// gate refuses. It is written by
/// <see cref="EnvelopeErrorWriter"/>, so the body is the endpoint's envelope, exactly as for an exception.
/// </summary>
public sealed class EnvelopeErrorResult : IResult, IStatusCodeHttpResult
{
    /// <summary>The challenge of a 401: the scheme and the realm a client reads, so the value is not changed once
    /// published. The realm is the product's, which the applications share, and not one application's.</summary>
    private const string ApiKeyChallenge = "ApiKey realm=\"atr-web\"";

    private readonly ResponseStatus _status;
    private readonly (string Name, string Value)? _header;
    private readonly bool _suppressRequestEvent;

    private EnvelopeErrorResult(int statusCode, ResponseStatus status, (string Name, string Value)? header = null,
        bool suppressRequestEvent = false)
    {
        StatusCode = statusCode;
        _status = status;
        _header = header;
        _suppressRequestEvent = suppressRequestEvent;
    }

    public int StatusCode { get; }

    int? IStatusCodeHttpResult.StatusCode => StatusCode;

    /// <summary>400 with one <see cref="ResponseError"/> per rejected field. The status repeats the code and the
    /// message of the first, so a client that reads the status alone states a reason. Throws
    /// <see cref="ArgumentException"/> for an empty list, which rejects no field.</summary>
    public static EnvelopeErrorResult Validation(List<ResponseError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.Count == 0)
        {
            throw new ArgumentException("A validation failure names a field.", nameof(errors));
        }

        return new EnvelopeErrorResult(StatusCodes.Status400BadRequest, new ResponseStatus
        {
            ErrorCode = errors[0].ErrorCode,
            Message = errors[0].Message,
            Errors = errors,
        });
    }

    /// <summary>400 <c>InvalidHost</c>: a request whose <c>Host</c> is not a name the service answers under. The
    /// body does not list those names. The request has no event in the log, at any level: the host check, which
    /// refuses without a credential, writes its own lines and bounds their number.</summary>
    public static EnvelopeErrorResult InvalidHost() => new(StatusCodes.Status400BadRequest,
        new ResponseStatus { ErrorCode = ErrorCodes.InvalidHost, Message = "The Host header does not name this service." },
        suppressRequestEvent: true);

    /// <summary>404 <c>NotFound</c>.</summary>
    public static EnvelopeErrorResult NotFound(string message) => FromStatus(StatusCodes.Status404NotFound, message);

    /// <summary>401 <c>Unauthorized</c>: no credential, or one that is not accepted. The challenge names the
    /// scheme a script answers with; a browser does not prompt for a scheme it does not know.</summary>
    public static EnvelopeErrorResult Unauthorized(string message) => FromStatus(StatusCodes.Status401Unauthorized, message,
        ("WWW-Authenticate", ApiKeyChallenge));

    /// <summary>403 <c>Forbidden</c>: a request that is not a GET and did not come from the service's own
    /// pages.</summary>
    public static EnvelopeErrorResult Forbidden(string message) => FromStatus(StatusCodes.Status403Forbidden, message);

    /// <summary>403 <c>WrongSessionHost</c>: a sign-in under a host name other than the one sessions live under,
    /// which <c>meta.sessionHost</c> states for the client to show.</summary>
    public static EnvelopeErrorResult WrongSessionHost(string sessionHost) => new(StatusCodes.Status403Forbidden,
        new ResponseStatus
        {
            ErrorCode = ErrorCodes.WrongSessionHost,
            Message = $"A browser signs in under the host name {sessionHost}; a cookie set under another name of "
                      + "this address would be sent to other services on it.",
            Meta = new Dictionary<string, string> { [ErrorMetaKeys.SessionHost] = sessionHost },
        });

    /// <summary>429 <c>TooManyRequests</c> with <c>Retry-After</c> in whole seconds, rounded up: refused API keys
    /// have stopped every key check.</summary>
    public static EnvelopeErrorResult TooManyRequests(string message, TimeSpan retryAfter) =>
        FromStatus(StatusCodes.Status429TooManyRequests, message, RetryAfter(retryAfter));

    /// <summary>429 <c>QuotaExceeded</c> with <c>Retry-After</c> in whole seconds, rounded up: the API key is
    /// accepted and its budget of requests holds none until then. The code tells a client this answer from
    /// <see cref="TooManyRequests"/>, which is about refused keys. The request has no event in the log, at any level:
    /// a script that runs past its budget would otherwise write one for each request, and the gate writes one line
    /// a minute for the key.</summary>
    public static EnvelopeErrorResult QuotaExceeded(TimeSpan retryAfter) => new(
        StatusCodes.Status429TooManyRequests,
        new ResponseStatus
        {
            ErrorCode = ErrorCodes.QuotaExceeded,
            Message = "This API key's budget of requests holds none; the time in Retry-After is until its next one.",
        }, RetryAfter(retryAfter), suppressRequestEvent: true);

    /// <summary>503 <c>ServiceBusy</c> with <c>Retry-After</c> in whole seconds, rounded up: the request waited
    /// for a place among the requests answered at one time and none came back. The code tells a client this answer
    /// from a 503 of a handler, which is about what the request asked for. The request has no event in the log, at
    /// any level: a client that asks while the service is busy would otherwise write one for each request, and
    /// <c>ConcurrencyLimit</c> writes one a minute.</summary>
    public static EnvelopeErrorResult ServiceBusy(TimeSpan retryAfter) => new(
        StatusCodes.Status503ServiceUnavailable,
        new ResponseStatus
        {
            ErrorCode = ErrorCodes.ServiceBusy,
            Message = "The service is answering as many requests as it answers at one time; ask again after the "
                      + "time in Retry-After.",
        }, RetryAfter(retryAfter), suppressRequestEvent: true);

    /// <summary>An error whose code is the name of its status, so that the two agree.</summary>
    private static EnvelopeErrorResult FromStatus(int statusCode, string message,
        (string Name, string Value)? header = null) => new(statusCode,
        new ResponseStatus { ErrorCode = EnvelopeErrorWriter.ErrorCodeFor(statusCode), Message = message }, header);

    private static (string Name, string Value) RetryAfter(TimeSpan wait) =>
        ("Retry-After", Math.Max(1, (long)Math.Ceiling(wait.TotalSeconds))
            .ToString(System.Globalization.CultureInfo.InvariantCulture));

    public Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (_header is (var name, var value))
        {
            httpContext.Response.Headers[name] = value;
        }

        return EnvelopeErrorWriter.WriteAsync(httpContext, StatusCode, _status, null, _suppressRequestEvent);
    }
}
