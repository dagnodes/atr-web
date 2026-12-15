using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ATR.WebUI.ServiceInterface.Access;

/// <summary>Configuration section <c>Quota</c>.</summary>
public sealed class RequestQuotaOptions
{
    public const string Section = "Quota";

    /// <summary>
    /// The requests under <c>/api</c> one API key makes in a minute, its sessions included. The default is sized from
    /// what the client sends: a page reads 1 or 2 requests when it opens and 1 on each refresh tick, 2 when the tick
    /// finds a new snapshot, and a walk through a report reads 1 for each page. Eight open pages, one of them walked
    /// at a page a second, beside a script that reads the overview every 5 seconds, come to about 90 a minute. The
    /// lower bound leaves room for a sign-in and the two reads of a report after it.
    /// </summary>
    [Range(10, 10000)]
    public int RequestsPerMinute { get; set; } = 120;
}

/// <summary>
/// One budget of requests for each API key, as a token bucket: it holds <see cref="Limit"/> requests, fills evenly at
/// <see cref="Limit"/> a minute, and has no queue, so a request without a token is refused at once with the time
/// until the next one. A key's sessions spend the key's budget, so a script that runs away slows its own operator
/// and no other, and the number of budgets is the number of lines in the key file. The clock is the monotonic one
/// (<see cref="TimeProvider.GetTimestamp"/>), so setting the host's time neither fills a budget nor holds it.
/// A budget bounds the requests of one credential; it does not keep connections or processor time free, which the
/// server's limits and the unit's bound.
/// </summary>
public sealed class RequestQuota
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time;
    private readonly long _origin;

    // The time in which one request comes back, rounded down, so that Limit of them fit the window exactly.
    private readonly TimeSpan _interval;

    // A budget holds a request while it is at most this far from full: Limit - 1 requests are out.
    private readonly TimeSpan _lastRequestOut;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Budget> _budgets = new(StringComparer.Ordinal);

    public RequestQuota(IOptions<RequestQuotaOptions> options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        Limit = options.Value.RequestsPerMinute;
        _time = time;
        _origin = time.GetTimestamp();
        _interval = TimeSpan.FromTicks(Window.Ticks / Limit);
        _lastRequestOut = TimeSpan.FromTicks(_interval.Ticks * (Limit - 1));
    }

    public int Limit { get; }

    /// <summary>
    /// Takes one request from the budget of the key <paramref name="keyId"/> names. Returns false when the budget
    /// holds none, with the time until it holds one; <paramref name="firstRefusal"/> is then true for the first
    /// refusal since that key's last accepted request, so a caller logs a budget that ran out once.
    /// </summary>
    public bool TryTake(string keyId, out TimeSpan retryAfter, out bool firstRefusal)
    {
        ArgumentNullException.ThrowIfNull(keyId);
        lock (_lock)
        {
            // Read under the lock, so the requests are counted in the order of their times.
            var now = _time.GetElapsedTime(_origin);
            if (!_budgets.TryGetValue(keyId, out var budget))
            {
                _budgets[keyId] = budget = new Budget();
            }

            // A budget is stored as the time at which it is full again: each request out moves that time one
            // interval on, and the clock brings the requests back.
            var untilFull = budget.FullAt > now ? budget.FullAt - now : TimeSpan.Zero;
            if (untilFull > _lastRequestOut)
            {
                retryAfter = untilFull - _lastRequestOut;
                firstRefusal = !budget.Refusing;
                budget.Refusing = true;
                return false;
            }

            budget.FullAt = now + untilFull + _interval;
            budget.Refusing = false;
            retryAfter = TimeSpan.Zero;
            firstRefusal = false;
            return true;
        }
    }

    private sealed class Budget
    {
        public TimeSpan FullAt { get; set; }

        public bool Refusing { get; set; }
    }
}
