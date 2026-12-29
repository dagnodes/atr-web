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
/// segment inside it, however long the whole answer then takes. The time the writes of the whole answer have is
/// kept here: <see cref="DownloadRate.GetSendTimeout"/> of its length by the injected clock, after which the
/// connection is closed and the request gives back the memory and the place it holds.</para>
/// <para>That time ends with the last write the server accepts, not with the client's last read: the
/// connection's buffers, the server's and the client's, take what they hold at once, so an answer that fits them
/// is sent before its client has read it.</para>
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
        var sendTimeout = services.GetRequiredService<DownloadRate>().GetSendTimeout(body.Length);
        var send = new Send(httpContext);
        using var timeoutSource = new CancellationTokenSource(sendTimeout, services.GetRequiredService<TimeProvider>());
        var abortRegistration = timeoutSource.Token.Register(static state => ((Send)state!).TimeOut(), send);
        try
        {
            foreach (var segment in body.Segments)
            {
                // The server cancels the request's token some time after Abort and completes a write to the
                // closed connection without an error, so the end of the answer's time is read from the send.
                if (send.TimedOut)
                {
                    break;
                }

                await response.Body.WriteAsync(segment, httpContext.RequestAborted).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (send.TimedOut)
        {
        }
        finally
        {
            // After this the clock does not close the connection, and a callback that had begun has returned.
            send.End();
            await abortRegistration.DisposeAsync().ConfigureAwait(false);
        }

        if (send.TimedOut)
        {
            var logger = services.GetRequiredService<ILogger<WholeEnvelopeResult>>();
            if (logger.IsEnabled(LogLevel.Information))
            {
                var method = LogText.Method(httpContext.Request.Method);
                var route = LogText.Route(httpContext.GetEndpoint());
                Log.NotTaken(logger, method, route, body.Length, (long)sendTimeout.TotalSeconds);
            }
        }
    }

    /// <summary>
    /// How one answer's send ended, decided once: by the writes, which all returned or of which one threw, or by
    /// the clock, which then closes the connection. The clock's callback and the writing method run on
    /// different threads, and whichever changes the state first has decided, so a connection is closed only
    /// while its answer is being written, and each connection closed here is logged, the last write's too.
    /// </summary>
    private sealed class Send(HttpContext context)
    {
        private const int Writing = 0;
        private const int Ended = 1;
        private const int OutOfTime = 2;

        private int _state = Writing;

        public bool TimedOut => Volatile.Read(ref _state) == OutOfTime;

        public void End() => Interlocked.CompareExchange(ref _state, Ended, Writing);

        public void TimeOut()
        {
            if (Interlocked.CompareExchange(ref _state, OutOfTime, Writing) == Writing)
            {
                context.Abort();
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
