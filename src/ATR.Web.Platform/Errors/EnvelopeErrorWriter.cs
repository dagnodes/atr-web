using System.Diagnostics;
using System.Net;
using ATR.Web.Platform.Access;
using ATR.Web.Platform.Endpoints;
using ATR.Web.PlatformModel.Types;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ATR.Web.Platform.Errors;

/// <summary>
/// The one writer of an error response. It instantiates the envelope the endpoint declared through
/// <see cref="EndpointConventions.ProducesEnvelope{TEnvelope}"/>, or <see cref="ErrorResponse"/> for a request that
/// matched no endpoint, sets <see cref="ErrorMetaKeys.TraceId"/> and writes JSON. It writes no line to the log: the code,
/// the trace id and the exception go into the request's one event (<see cref="RequestLog"/>). The security-header
/// middleware (<c>Configure/Security.cs</c>) sets <c>Cache-Control: no-store</c> on it, as on every <c>/api</c> response.
/// </summary>
public static class EnvelopeErrorWriter
{
    /// <summary>Writes the error. With <paramref name="suppressRequestEvent"/> the request has no event in the log: the
    /// caller reports such refusals with a line of its own, at a bounded rate.</summary>
    public static async Task WriteAsync(HttpContext context, int statusCode, ResponseStatus status, Exception? exception,
        bool suppressRequestEvent = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(status);
        var services = context.RequestServices;
        var development = services.GetRequiredService<IHostEnvironment>().IsDevelopment();
        var envelopeType = EndpointOf(context)?.Metadata.GetMetadata<EnvelopeMetadata>()?.EnvelopeType ?? typeof(ErrorResponse);
        var envelope = (IHasResponseStatus)Activator.CreateInstance(envelopeType)!;

        var traceId = Activity.Current?.Id ?? context.TraceIdentifier;
        status.Meta ??= [];
        status.Meta[ErrorMetaKeys.TraceId] = traceId;
        if (development && exception is not null)
        {
            status.StackTrace = exception.ToString();
        }

        envelope.ResponseStatus = status;

        var outcome = RequestOutcome.Get(context);
        if (suppressRequestEvent)
        {
            outcome?.SuppressEvent();
        }
        else
        {
            outcome?.Fail(status.ErrorCode, traceId, exception);
        }

        context.Response.StatusCode = statusCode;
        var serializerOptions = services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
        await context.Response.WriteAsJsonAsync(envelope, envelopeType, serializerOptions, context.RequestAborted)
            .ConfigureAwait(false);
    }

    /// <summary>The endpoint a request matched: the exception handler clears it from the context and keeps it on its
    /// feature.</summary>
    internal static Endpoint? EndpointOf(HttpContext context) =>
        context.Features.Get<IExceptionHandlerFeature>()?.Endpoint ?? context.GetEndpoint();

    /// <summary>The code of a failure that has no code of its own: the name of its <see cref="HttpStatusCode"/> member,
    /// such as <c>NotFound</c> for 404 and <c>RequestEntityTooLarge</c> for 413, and <c>Error</c> for a status without
    /// one.</summary>
    public static string ErrorCodeFor(int statusCode) => Enum.GetName((HttpStatusCode)statusCode) ?? ErrorCodes.Unnamed;
}
