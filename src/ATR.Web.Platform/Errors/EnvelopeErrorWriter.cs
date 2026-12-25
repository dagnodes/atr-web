using System.Diagnostics;
using ATR.Web.Platform.Access;
using ATR.Web.Platform.Endpoints;
using ATR.Web.PlatformModel.Types;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ATR.Web.Platform.Errors;

/// <summary>
/// The one writer of an error response. It instantiates the envelope the endpoint declared through
/// <see cref="EndpointConventions.ProducesEnvelope{TEnvelope}"/>, or <see cref="ErrorResponse"/> for a request that
/// matched no endpoint, sets <see cref="ErrorMetaKeys.TraceId"/>, logs at Warning for 4xx and Error for 5xx unless the
/// caller names another level or <see cref="LogLevel.None"/> for no line, and writes JSON. The line names the
/// endpoint's route pattern, not the request's path, which is the client's text (<see cref="LogText"/>). The
/// security-header middleware (<c>Configure/Security.cs</c>) sets <c>Cache-Control: no-store</c> on it, as on
/// every <c>/api</c> response.
/// </summary>
public static partial class EnvelopeErrorWriter
{
    public static async Task WriteAsync(HttpContext context, int statusCode, ResponseStatus status, Exception? exception,
        LogLevel? logLevel = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(status);
        var services = context.RequestServices;
        var development = services.GetRequiredService<IHostEnvironment>().IsDevelopment();
        // The exception handler clears the endpoint from the context and keeps it on its feature.
        var endpoint = context.Features.Get<IExceptionHandlerFeature>()?.Endpoint ?? context.GetEndpoint();
        var envelopeType = endpoint?.Metadata.GetMetadata<EnvelopeMetadata>()?.EnvelopeType ?? typeof(ErrorResponse);
        var envelope = (IHasResponseStatus)Activator.CreateInstance(envelopeType)!;

        var traceId = Activity.Current?.Id ?? context.TraceIdentifier;
        status.Meta ??= [];
        status.Meta[ErrorMetaKeys.TraceId] = traceId;
        if (development && exception is not null)
        {
            status.StackTrace = exception.ToString();
        }

        envelope.ResponseStatus = status;

        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(EnvelopeErrorWriter));
        var level = logLevel
            ?? (statusCode >= StatusCodes.Status500InternalServerError ? LogLevel.Error : LogLevel.Warning);
        if (level != LogLevel.None && logger.IsEnabled(level))
        {
            var method = LogText.Method(context.Request.Method);
            var route = LogText.Route(endpoint);
            Log.ErrorResponse(logger, level, exception, method, route, statusCode, status.ErrorCode, traceId);
        }

        context.Response.StatusCode = statusCode;
        var serializerOptions = services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
        await context.Response.WriteAsJsonAsync(envelope, envelopeType, serializerOptions, context.RequestAborted)
            .ConfigureAwait(false);
    }

    /// <summary>The status's reason phrase without spaces: 404 is <c>NotFound</c>, 503 <c>ServiceUnavailable</c>.</summary>
    public static string ErrorCodeFor(int statusCode)
    {
        var reason = ReasonPhrases.GetReasonPhrase(statusCode).Replace(" ", "", StringComparison.Ordinal);
        return reason.Length > 0 ? reason : ErrorCodes.Unnamed;
    }

    private static partial class Log
    {
        [LoggerMessage(Message = "{Method} {Route} returned {StatusCode} {ErrorCode}, trace {TraceId}")]
        public static partial void ErrorResponse(ILogger logger, LogLevel level, Exception? exception, string method,
            string route, int statusCode, string errorCode, string traceId);
    }
}
