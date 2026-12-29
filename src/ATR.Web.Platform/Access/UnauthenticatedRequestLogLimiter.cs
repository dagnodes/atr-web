using Microsoft.Extensions.Logging;

namespace ATR.Web.Platform.Access;

/// <summary>
/// Limits what clients without an accepted credential write to the log: in each <see cref="Window"/>, the first
/// <see cref="Limit"/> of their requests have lines and the others have none. No quota counts such a request, and the
/// log files are bounded in number and size, so a client that writes a line for each request it sends could push out
/// what the files hold about everyone else.
/// <para>A server error of such a request has an allowance of its own, of the same size. It tells the operator of
/// a fault of the service, which a flood of ordinary refusals must not hide; it is limited too, since a client that
/// found a request that fails can repeat it.</para>
/// <para>The first request of a kind without a line writes a Warning, once a window, with the number that had none since
/// the last such line; the count of a burst's tail is written with the next one, whenever that is. The clock is the
/// monotonic one (<see cref="TimeProvider.GetTimestamp"/>).</para>
/// </summary>
internal sealed partial class UnauthenticatedRequestLogLimiter(TimeProvider time,
    ILogger<UnauthenticatedRequestLogLimiter> logger)
{
    /// <summary>A script that asks every few seconds with a key that was revoked has a line for each request; one that
    /// asks in a loop does not.</summary>
    public const int Limit = 60;

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Allowance _requests = new();
    private readonly Allowance _serverErrors = new();

    /// <summary>True when the lines of one more request may be written in this window.</summary>
    public bool TryTakeRequest()
    {
        var taken = _requests.TryTake(time, out var unreported);
        if (unreported is { } count)
        {
            LogRequestLimitReached(logger, Limit, count);
        }

        return taken;
    }

    /// <summary>True when the event of one more request that ended in a server error may be written in this
    /// window.</summary>
    public bool TryTakeServerError()
    {
        var taken = _serverErrors.TryTake(time, out var unreported);
        if (unreported is { } count)
        {
            LogServerErrorLimitReached(logger, Limit, count);
        }

        return taken;
    }

    /// <summary>What one kind of request may still write in the window that runs.</summary>
    private sealed class Allowance
    {
        private readonly Lock _lock = new();
        private long? _startedAt;
        private int _taken;
        private bool _reported;
        private long _unreported;

        /// <summary><paramref name="unreported"/> has a value for the one request of a window that writes the
        /// Warning.</summary>
        public bool TryTake(TimeProvider time, out long? unreported)
        {
            unreported = null;
            lock (_lock)
            {
                var now = time.GetTimestamp();
                if (_startedAt is not { } startedAt || time.GetElapsedTime(startedAt, now) >= Window)
                {
                    _startedAt = now;
                    _taken = 0;
                    _reported = false;
                }

                if (_taken < Limit)
                {
                    _taken++;
                    return true;
                }

                if (_reported)
                {
                    _unreported++;
                    return false;
                }

                _reported = true;
                unreported = _unreported;
                // This request has no line of its own either.
                _unreported = 1;
                return false;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Limit} requests without an accepted credential have a line "
        + "in this log within a minute, and further ones have none until the minute is over; {Unreported} had none "
        + "between the last line of this kind and this one")]
    private static partial void LogRequestLimitReached(ILogger logger, int limit, long unreported);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Limit} server errors of requests without an accepted "
        + "credential have a line in this log within a minute, and further ones have none until the minute is over; "
        + "{Unreported} had none between the last line of this kind and this one")]
    private static partial void LogServerErrorLimitReached(ILogger logger, int limit, long unreported);
}
