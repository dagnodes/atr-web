using System.ComponentModel.DataAnnotations;
using ATR.Web.Platform.Configure;
using Microsoft.Extensions.Options;

namespace ATR.Web.Platform.Access;

/// <summary>Configuration section <c>Concurrency</c>.</summary>
public sealed class ConcurrencyLimitOptions
{
    public const string Section = "Concurrency";

    /// <summary>
    /// The requests under a credential that are answered at one time. Without a value the service infers the count from
    /// its memory limit (<see cref="RequestCapacity"/>). The upper bound is the listener's connections, each of which
    /// carries one request at a time.
    /// </summary>
    [Range(1, Listen.MaxConnections)]
    public int? MaxRequests { get; set; }
}

/// <summary>
/// The count of requests answered at one time, resolved once: the configured one, or one inferred from the memory
/// limit. A request holds what its handler read and its serialized answer until the answer is sent, so the memory the
/// service needs grows with the count.
/// <para>The estimate is <see cref="BytesPerRequest"/> for each request, which holds the service's own memory too. The
/// counts it gives under 512, 768 and 1024 MiB are measured, with requests that read two files of 1 MiB each (the table
/// in <c>docs/configuration.md</c>): each left about a quarter of the limit free. It is not a measured cost of one
/// request: a count it does not cover is reported at start and not refused.</para>
/// </summary>
public sealed class RequestCapacity
{
    /// <summary>The count without a configured one and without a known memory limit, whatever memory the host
    /// has.</summary>
    public const int DefaultMaxRequests = 2;

    /// <summary>What the estimate takes for each request answered at one time.</summary>
    public const long BytesPerRequest = 256L * 1024 * 1024;

    public RequestCapacity(IOptions<ConcurrencyLimitOptions> options, MemoryLimit memory)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(memory);
        Memory = memory;
        EstimatedMaxRequests = memory.Bytes is { } bytes ? EstimateMaxRequests(bytes) : null;
        IsConfigured = options.Value.MaxRequests is not null;
        MaxRequests = options.Value.MaxRequests ?? EstimatedMaxRequests ?? DefaultMaxRequests;
    }

    public MemoryLimit Memory { get; }

    /// <summary>The count the service answers at one time.</summary>
    public int MaxRequests { get; }

    /// <summary>True where <see cref="MaxRequests"/> is the setting's.</summary>
    public bool IsConfigured { get; }

    /// <summary>The count the memory limit gives, at least 1; null without a known limit.</summary>
    public int? EstimatedMaxRequests { get; }

    /// <summary>True where the memory limit is known and is under what the estimate takes for
    /// <see cref="MaxRequests"/>. A limit under the estimate for one request is exceeded by every count.</summary>
    public bool ExceedsEstimate => Memory.Bytes is { } bytes && bytes < EstimateBytes(MaxRequests);

    /// <summary>The memory the estimate takes for <paramref name="maxRequests"/> requests at one time.</summary>
    public static long EstimateBytes(int maxRequests) => maxRequests * BytesPerRequest;

    /// <summary>The largest count whose estimate the limit covers, from 1 to the listener's connections.</summary>
    internal static int EstimateMaxRequests(long limitBytes) =>
        (int)Math.Clamp(limitBytes / BytesPerRequest, 1, Listen.MaxConnections);
}
