namespace ATR.WebUI.ServiceInterface.Access;

/// <summary>
/// Limits how often a presented API key is checked after failures: once <see cref="Limit"/> checks of the last
/// <see cref="Window"/> have failed, no further check begins until the oldest of them is a <see cref="Window"/>
/// old. The window moves with the clock, so no minute holds more than <see cref="Limit"/> failed checks. One count
/// serves the whole service: every client of a loopback listener has the address 127.0.0.1, so a count per address
/// would be the same count. A local process that floods failures therefore delays a sign-in and a script's key; an
/// open session is not affected, since a session cookie is not a key check.
/// </summary>
public sealed class FailedAttempts(TimeProvider time)
{
    public const int Limit = 10;

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Lock _lock = new();

    // The checks that count against the limit, oldest first; never more than Limit entries.
    private readonly List<(long Attempt, DateTimeOffset At)> _counted = new(Limit);
    private long _lastAttempt;

    /// <summary>
    /// Begins a key check. Returns false, with the time until a check may begin, while the limit is reached. A check
    /// that begins counts as failed from that moment, under the lock that read the count, so checks that run together
    /// stay within the limit between them; <see cref="Succeeded"/> takes that one check back by its
    /// <paramref name="attempt"/> number.
    /// </summary>
    public bool TryBegin(out long attempt, out TimeSpan retryAfter)
    {
        var now = time.GetUtcNow();
        lock (_lock)
        {
            // An entry dated after now is from before the clock was set back, and would hold its place until the
            // clock caught up with it.
            _counted.RemoveAll(counted => now - counted.At >= Window || counted.At > now);
            if (_counted.Count >= Limit)
            {
                attempt = 0;
                retryAfter = _counted[0].At + Window - now;
                return false;
            }

            attempt = ++_lastAttempt;
            retryAfter = TimeSpan.Zero;
            _counted.Add((attempt, now));
            return true;
        }
    }

    /// <summary>Takes back the failure <see cref="TryBegin"/> counted for the check with this number, which accepted
    /// its key. A check that has left the window by then has no entry to take back.</summary>
    public void Succeeded(long attempt)
    {
        lock (_lock)
        {
            _counted.RemoveAll(counted => counted.Attempt == attempt);
        }
    }
}
