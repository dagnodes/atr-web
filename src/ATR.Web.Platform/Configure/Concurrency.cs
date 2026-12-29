using ATR.Web.Platform.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ATR.Web.Platform.Configure;

public static partial class Concurrency
{
    /// <summary>
    /// Registers the limit on the requests answered at one time, which <c>UseApiAccess</c> runs a request within, and
    /// the count it holds them to (<see cref="RequestCapacity"/>). The memory limit is read once, when the host starts:
    /// a limit changed while the service runs does not change the count.
    /// <paramref name="maxFileBytes"/> is the most the application reads of one file for a request. It is not
    /// a setting and no count follows from it: the start's line states it, because the estimate behind an inferred
    /// count was made with files of 1 MiB.
    /// </summary>
    public static WebApplicationBuilder AddConcurrencyLimit(this WebApplicationBuilder builder, int maxFileBytes)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddOptions<ConcurrencyLimitOptions>()
            .BindConfiguration(ConcurrencyLimitOptions.Section)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        builder.Services.TryAddSingleton(_ => MemoryLimit.Read());
        builder.Services.AddSingleton<RequestCapacity>();
        builder.Services.AddSingleton<ConcurrencyLimit>();
        builder.Services.AddHostedService(services => new CapacityAtStart(
            services.GetRequiredService<RequestCapacity>(), services.GetRequiredService<DownloadRate>(), maxFileBytes,
            services.GetRequiredService<ILogger<CapacityAtStart>>()));
        return builder;
    }

    /// <summary>Writes one line when the host starts: the memory limit, the count of requests answered at one time and
    /// where it comes from, the minimum download speed and the size of a file a request reads. A second line, a Warning,
    /// follows where the memory limit is under the estimate for that count; the service runs either way.</summary>
    internal sealed partial class CapacityAtStart(RequestCapacity capacity, DownloadRate downloadRate, int maxFileBytes,
        ILogger<CapacityAtStart> logger) : IHostedService
    {
        private const long MiB = 1024 * 1024;

        public Task StartAsync(CancellationToken cancellationToken)
        {
            if (logger.IsEnabled(LogLevel.Information))
            {
                var memoryLimit = Describe(capacity.Memory);
                var origin = DescribeOrigin(capacity);
                LogCapacity(logger, memoryLimit, capacity.MaxRequests, origin, downloadRate.KbitPerSecond,
                    maxFileBytes / 1024);
            }

            if (capacity is { ExceedsEstimate: true, Memory.Bytes: { } limit, EstimatedMaxRequests: { } estimated }
                && logger.IsEnabled(LogLevel.Warning))
            {
                var needed = RequestCapacity.EstimateBytes(capacity.MaxRequests) / MiB;
                if (limit < RequestCapacity.EstimateBytes(1))
                {
                    LogLimitTooLow(logger, limit / MiB, capacity.MaxRequests, needed);
                }
                else
                {
                    LogCountTooHigh(logger, limit / MiB, capacity.MaxRequests, needed, estimated);
                }
            }

            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        private static string Describe(MemoryLimit memory) => memory switch
        {
            { Bytes: { } bytes } => $"{bytes / MiB} MiB",
            { ReadFailure: { } failure } => $"not known ({failure})",
            _ => "none",
        };

        private static string DescribeOrigin(RequestCapacity capacity) => capacity switch
        {
            { IsConfigured: true } => "configured",
            { EstimatedMaxRequests: not null } => "inferred",
            _ => "default",
        };

        [LoggerMessage(Level = LogLevel.Information, Message = "Memory limit: {MemoryLimit}; requests answered at one "
            + "time: {MaxRequests} ({Origin}); minimum download speed: {MinKbitPerSecond} kbit/s; largest file read for "
            + "a request: {MaxFileKiB} KiB")]
        private static partial void LogCapacity(ILogger logger, string memoryLimit, int maxRequests, string origin,
            int minKbitPerSecond, int maxFileKiB);

        [LoggerMessage(Level = LogLevel.Warning, Message = "The memory limit of {LimitMiB} MiB is low: answering "
            + "{MaxRequests} request(s) at one time takes {NeededMiB} MiB by the service's estimate. Under load requests "
            + "can fail with a 500, or the kernel can end the process. Raise the limit (MemoryMax= of the unit)")]
        private static partial void LogLimitTooLow(ILogger logger, long limitMiB, int maxRequests, long neededMiB);

        [LoggerMessage(Level = LogLevel.Warning, Message = "The memory limit of {LimitMiB} MiB is low for "
            + "Concurrency:MaxRequests={MaxRequests}, which takes {NeededMiB} MiB by the service's estimate. Under load "
            + "requests can fail with a 500, or the kernel can end the process. Raise the limit (MemoryMax= of the "
            + "unit), or lower the setting to {EstimatedMaxRequests} or leave it out")]
        private static partial void LogCountTooHigh(ILogger logger, long limitMiB, int maxRequests, long neededMiB,
            int estimatedMaxRequests);
    }
}
