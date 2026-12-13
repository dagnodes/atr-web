namespace ATR.WebUI.ServiceInterface.Access;

/// <summary>
/// Limits how often a presented API key is checked after failures: once <see cref="Limit"/> checks of the last
/// <see cref="Window"/> have failed, no further check begins until the oldest of them is a <see cref="Window"/>
/// old. The window moves with the clock, so no minute holds more than <see cref="Limit"/> failed checks. The clock
/// is the monotonic one (<see cref="TimeProvider.GetTimestamp"/>), so setting the host's time neither empties the
/// window nor holds it. One count
/// serves the whole service: every client of a loopback listener has the address 127.0.0.1, so a count per address
/// would be the same count. A local process that floods failures therefore delays a sign-in and a script's key; an
/// open session is not affected, since a session cookie is not a key check.
/// </summary>
public sealed class FailedAttempts(TimeProvider time)
{
    public const int Limit = 10;

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Lock _lock = new();

    // The checks that count against the limit, oldest first; never more than Limit entries. At is a timestamp of
    // the monotonic clock.
    private readonly List<(long Attempt, long At)> _counted = new(Limit);
    private long _lastAttempt;

    /// <summary>
    /// Begins a key check. Returns false, with the time until a check may begin, while the limit is reached. A check
    /// that begins counts as failed from that moment, under the lock that read the count, so checks that run together
    /// stay within the limit between them; <see cref="Succeeded"/> takes that one check back by its
    /// <paramref name="attempt"/> number.
    /// </summary>
    public bool TryBegin(out long attempt, out TimeSpan retryAfter)
    {
        lock (_lock)
        {
            // Read under the lock, so the entries are in the order of their times. A check that read the clock, then
            // waited for the lock, would hold a time before the entries of the checks that ran in between.
            var now = time.GetTimestamp();
            _counted.RemoveAll(counted => time.GetElapsedTime(counted.At, now) >= Window);
            if (_counted.Count >= Limit)
            {
                attempt = 0;
                retryAfter = Window - time.GetElapsedTime(_counted[0].At, now);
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
