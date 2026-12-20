using ATR.Web.Platform.Access;
using ATR.Web.Platform.Configure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ATR.Web.Platform.Endpoints;

/// <summary>
/// A 200 whose JSON body was serialized before the result runs, so running it sends bytes and does not call
/// a getter or a converter (<see cref="EndpointConventions.ProducesEnvelope{TEnvelope}"/>).
/// <para>The body is written to the connection a segment at a time, each after the one before it left the
/// server's buffer, so the server does not hold a second copy of a long answer while a client reads it. The
/// listener's minimum send rate gives each write its grace period at the least, counted from that write, so it
/// closes the connection of a client that leaves one segment waiting longer, and not of one that takes each
/// segment inside it, however long the whole answer then takes. The time the whole answer has is kept here:
/// <see cref="Listen.TimeToSend"/> of its length by the injected clock, after which the connection is closed and
/// the request gives back the memory and the place it holds.</para>
/// </summary>
internal sealed partial class WholeEnvelopeResult(WholeEnvelopeBody body) : IResult
{
    public async Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        var response = httpContext.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength = body.Length;
        var services = httpContext.RequestServices;
        var allowed = Listen.TimeToSend(body.Length);
        using var sendEnds = new CancellationTokenSource(allowed, services.GetRequiredService<TimeProvider>());
        await using var closing = sendEnds.Token
            .Register(static context => ((HttpContext)context!).Abort(), httpContext).ConfigureAwait(false);
        // The server cancels the request's token some time after Abort and completes a write to the closed
        // connection without an error, so the end of the answer's time is read from its own token.
        var written = 0;
        try
        {
            foreach (var segment in body.Segments)
            {
                if (sendEnds.IsCancellationRequested)
                {
                    break;
                }

                await response.Body.WriteAsync(segment, httpContext.RequestAborted).ConfigureAwait(false);
                written++;
            }
        }
        catch (OperationCanceledException) when (sendEnds.IsCancellationRequested)
        {
        }

        if (written < body.Segments.Count && sendEnds.IsCancellationRequested)
        {
            var logger = services.GetRequiredService<ILogger<WholeEnvelopeResult>>();
            if (logger.IsEnabled(LogLevel.Information))
            {
                var method = LogText.Method(httpContext.Request.Method);
                var route = LogText.Route(httpContext.GetEndpoint());
                Log.NotTaken(logger, method, route, body.Length, (long)allowed.TotalSeconds);
            }
        }
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "{Method} {Route}: the client did not take an answer "
            + "of {Bytes} bytes within {Seconds} seconds, and its connection is closed")]
        public static partial void NotTaken(ILogger logger, string method, string route, long bytes, long seconds);
    }
}
