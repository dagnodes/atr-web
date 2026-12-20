using System.ComponentModel.DataAnnotations;
using System.Threading.RateLimiting;
using ATR.Web.Platform.Configure;
using ATR.Web.Platform.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ATR.Web.Platform.Access;

/// <summary>Configuration section <c>Concurrency</c>.</summary>
public sealed class ConcurrencyLimitOptions
{
    public const string Section = "Concurrency";

    /// <summary>
    /// The requests under a credential that are answered at one time. A request holds what its handler read and
    /// its serialized answer until the answer is sent, so the memory the service needs grows with this count, and
    /// the default leaves a third of the unit's <c>MemoryMax=512M</c> free in the measure of
    /// <c>docs/configuration.md</c>, where 4 left a hundredth: a host that raises one raises the other. The upper bound is the listener's connections, each of which
    /// carries one request at a time.
    /// </summary>
    [Range(1, Listen.MaxConnections)]
    public int MaxRequests { get; set; } = 2;
}

/// <summary>
/// Bounds the requests answered at one time, which bounds the memory their handlers and answers hold together:
/// <see cref="Limit"/> requests have a place, and a further one waits for a place in the order it arrived, for
/// <see cref="MaxWait"/> at most, and is then a 503 <c>ServiceBusy</c> with <c>Retry-After</c>. A request keeps
/// its place from before its handler runs until its answer is written to the connection, so the bytes of an
/// answer that is being sent are counted too. An answer has the time of its length at the listener's minimum
/// send rate (<see cref="Listen.GetResponseSendTimeout"/>); then its connection is closed, which gives the place back.
/// <para>The access gate runs first (<c>UseApiAccess</c>), and a request takes a place only where the gate let it
/// through under an API key or a session: a request without a credential, which the gate refused or which needs
/// none, neither waits nor makes another wait. A request that waits or is refused here has spent one request of
/// its key's budget. A flood of refusals writes one log line a minute.</para>
/// </summary>
public sealed partial class ConcurrencyLimit : IDisposable
{
    /// <summary>How long a request waits for a place. Places come back within milliseconds while answers are
    /// small and their readers fast, so the wait is what pages that read at the same moment need and no
    /// more: a request that waits holds a connection.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(10);

    /// <summary>The <c>Retry-After</c> of a refusal. The service does not know when a place comes back.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan LogInterval = TimeSpan.FromMinutes(1);

    private readonly ConcurrencyLimiter _limiter;
    private readonly TimeProvider _time;
    private readonly ILogger<ConcurrencyLimit> _logger;
    private readonly long _origin;
    private readonly Lock _logLock = new();
    private TimeSpan? _refusalLoggedAt;

    public ConcurrencyLimit(IOptions<ConcurrencyLimitOptions> options, TimeProvider time,
        ILogger<ConcurrencyLimit> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        Limit = options.Value.MaxRequests;
        _time = time;
        _logger = logger;
        _origin = time.GetTimestamp();
        _limiter = new ConcurrencyLimiter(new ConcurrencyLimiterOptions
        {
            PermitLimit = Limit,
            // Every request the listener can hold may wait: HTTP/1.1 carries one request on a connection at
            // a time, so the wait is bounded by the connections and by MaxWait, not by a second count.
            QueueLimit = Listen.MaxConnections,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        });
    }

    public int Limit { get; }

    /// <summary>The requests that wait for a place at this moment, for a test to read.</summary>
    internal long QueuedRequestCount => _limiter.GetStatistics()?.CurrentQueuedCount ?? 0;

    /// <summary>Runs <paramref name="next"/> with a place, which is given back when it returns or throws. Without
    /// a place after <see cref="MaxWait"/> the refusal is written and <paramref name="next"/> does not run. A
    /// request whose client has left before <paramref name="next"/> starts is not answered and does not run,
    /// and a place it was given goes back at once; one that leaves later ends as its handler ends it.</summary>
    public async Task RunAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (context.RequestAborted.IsCancellationRequested)
        {
            return;
        }

        using var lease = await AcquireLeaseAsync(context.RequestAborted).ConfigureAwait(false);
        // Read again after the wait, whatever its outcome: a place can come back in the moment the client
        // leaves, and a handler that started then would work for nobody while a request that waits is held up.
        if (context.RequestAborted.IsCancellationRequested)
        {
            return;
        }

        if (lease.IsAcquired)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (TryBeginRefusalLog())
        {
            Log.Busy(_logger, Limit, (int)MaxWait.TotalSeconds);
        }

        await EnvelopeErrorResult.ServiceBusy(RetryAfter).ExecuteAsync(context).ConfigureAwait(false);
    }

    public void Dispose() => _limiter.Dispose();

    /// <summary>A place, or a lease that holds none: the wait ended, the client left, or more requests wait than
    /// the listener has connections.</summary>
    private async ValueTask<RateLimitLease> AcquireLeaseAsync(CancellationToken requestAborted)
    {
        var lease = _limiter.AttemptAcquire();
        if (lease.IsAcquired)
        {
            return lease;
        }

        // The limiter gives a place to no caller of AttemptAcquire while a request waits, so the order of
        // arrival holds. The timer is the injected clock's, and only a request that waits makes one.
        using var queueTimeout = new CancellationTokenSource(MaxWait, _time);
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(requestAborted, queueTimeout.Token);
        try
        {
            var queuedLease = await _limiter.AcquireAsync(1, linkedCancellation.Token).ConfigureAwait(false);
            lease.Dispose();
            return queuedLease;
        }
        catch (OperationCanceledException)
        {
            // The limiter took the request out of its queue; the lease that failed above states the outcome.
            return lease;
        }
    }

    /// <summary>True for one refusal in <see cref="LogInterval"/>, by the monotonic clock.</summary>
    private bool TryBeginRefusalLog()
    {
        lock (_logLock)
        {
            var now = _time.GetElapsedTime(_origin);
            if (_refusalLoggedAt is { } logged && now - logged < LogInterval)
            {
                return false;
            }

            _refusalLoggedAt = now;
            return true;
        }
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Warning, Message = "The service answers {Limit} requests at one time "
            + "(Concurrency:MaxRequests) and a request waited {Wait} seconds without a place: it is refused with "
            + "a 503, and this line is written once a minute while that goes on")]
        public static partial void Busy(ILogger logger, int limit, int wait);
    }
}
