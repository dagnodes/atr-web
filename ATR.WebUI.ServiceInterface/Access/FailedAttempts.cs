namespace ATR.WebUI.ServiceInterface.Access;

/// <summary>
/// Limits how often a presented API key is checked after failures: <see cref="Limit"/> failed checks within
/// <see cref="Window"/> stop every further check until the window ends. One count serves the whole service: every
/// client of a loopback listener has the address 127.0.0.1, so a count per address would be the same count. A local
/// process that floods failures therefore delays a sign-in and a script's key for up to a minute; an open session
/// is not affected, since a session cookie is not a key check.
/// </summary>
public sealed class FailedAttempts(TimeProvider time)
{
    public const int Limit = 10;

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Lock _lock = new();
    private DateTimeOffset _windowStart;
    private int _count;

    /// <summary>
    /// Returns null when a key may be checked now, and otherwise the time until one may be. A check that begins
    /// counts as failed until <see cref="Succeeded"/> takes it back, and the count is read and raised under one lock,
    /// so checks that run at the same moment stay within the limit between them.
    /// </summary>
    public TimeSpan? Begin()
    {
        var now = time.GetUtcNow();
        lock (_lock)
        {
            if (now - _windowStart >= Window || now < _windowStart)
            {
                _windowStart = now;
                _count = 0;
            }

            if (_count >= Limit)
            {
                return _windowStart + Window - now;
            }

            _count++;
            return null;
        }
    }

    /// <summary>Takes back the failure <see cref="Begin"/> counted for a check that accepted its key.</summary>
    public void Succeeded()
    {
        lock (_lock)
        {
            if (_count > 0)
            {
                _count--;
            }
        }
    }
}
