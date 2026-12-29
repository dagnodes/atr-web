using ATR.Web.Platform.Access;
using ATR.Web.Platform.Configure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ATR.Web.Tests;

/// <summary>
/// The count of requests answered at one time, from the setting or the memory limit, and what the start writes about
/// it: one line with the count, where it comes from and the limits beside it, and a Warning where the memory limit is
/// under the estimate. <c>ConcurrencyLimitTests</c> has what the count does, and <c>MemoryLimitTests</c> how the limit
/// is read.
/// </summary>
[TestFixture]
public sealed class RequestCapacityTests
{
    private const long MiB = 1024 * 1024;
    private static readonly MemoryLimit NotKnown = MemoryLimit.NotKnown("/sys/fs/cgroup/x: denied");

    private static RequestCapacity Resolve(MemoryLimit memory, int? configured = null) =>
        new(Options.Create(new ConcurrencyLimitOptions { MaxRequests = configured }), memory);

    /// <summary>One request for each whole 256 MiB of the limit, from 1 to the listener's 100 connections.</summary>
    [TestCase(0, 1)]
    [TestCase(256 * MiB, 1)]
    [TestCase((512 * MiB) - 1, 1)]
    [TestCase(512 * MiB, 2)]
    [TestCase((768 * MiB) - 1, 2)]
    [TestCase(768 * MiB, 3)]
    [TestCase((1024 * MiB) - 1, 3)]
    [TestCase(1024 * MiB, 4)]
    [TestCase(8192 * MiB, 32)]
    [TestCase((25600 * MiB) - 1, 99)]
    [TestCase(25600 * MiB, 100)]
    [TestCase(65536 * MiB, 100)]
    [TestCase(long.MaxValue, 100)]
    public void WithoutASettingTheCountFollowsFromTheMemoryLimit(long limitBytes, int count)
    {
        var capacity = Resolve(MemoryLimit.Of(limitBytes));
        Assert.That((capacity.MaxRequests, capacity.IsConfigured), Is.EqualTo((count, false)));
    }

    [Test]
    public void WithoutASettingAndAKnownLimitTheCountIsTwo()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Resolve(MemoryLimit.None).MaxRequests, Is.EqualTo(2));
            Assert.That(Resolve(NotKnown).MaxRequests, Is.EqualTo(2));
            Assert.That(new ConcurrencyLimitOptions().MaxRequests, Is.Null, "nothing is configured as shipped");
        }
    }

    [Test]
    public void AConfiguredCountIsTakenWhateverTheLimit()
    {
        using (Assert.EnterMultipleScope())
        {
            foreach (var memory in new[] { MemoryLimit.None, NotKnown, MemoryLimit.Of(128 * MiB), MemoryLimit.Of(8192 * MiB) })
            {
                var capacity = Resolve(memory, configured: 7);
                Assert.That((capacity.MaxRequests, capacity.IsConfigured), Is.EqualTo((7, true)), memory.ToString());
            }
        }
    }

    /// <summary>The lines a start of the whole host writes about its count.</summary>
    private static async Task<IReadOnlyList<(LogLevel Level, string Text)>> LinesOfAStartAsync(MemoryLimit memory,
        params (string Key, string Value)[] settings)
    {
        var log = new CapturingLogger<Concurrency.CapacityAtStart>();
        await using var host = await TestHost.StartAsync("Production", configure: builder =>
        {
            builder.Services.AddSingleton(memory);
            builder.Services.AddSingleton<ILogger<Concurrency.CapacityAtStart>>(log);
            foreach (var (key, value) in settings)
            {
                builder.Configuration[key] = value;
            }
        }).ConfigureAwait(false);
        return log.Lines;
    }

    private static string Line(string memory, int count, string origin, int kbit = 256) => $"Memory limit: {memory}; "
        + $"requests answered at one time: {count} ({origin}); minimum download speed: {kbit} kbit/s; "
        + "largest file read for a request: 1024 KiB";

    [Test]
    public async Task TheStartSaysWhatTheCountIsAndWhereItComesFrom()
    {
        var inferred = await LinesOfAStartAsync(MemoryLimit.Of(1024 * MiB)).ConfigureAwait(false);
        var unlimited = await LinesOfAStartAsync(MemoryLimit.None).ConfigureAwait(false);
        var notKnown = await LinesOfAStartAsync(NotKnown).ConfigureAwait(false);
        var configured = await LinesOfAStartAsync(MemoryLimit.Of(1024 * MiB), ("Concurrency:MaxRequests", "4"),
            ("Download:MinKbitPerSecond", "64")).ConfigureAwait(false);
        // A drop-in that empties the variable leaves the setting out.
        var emptied = await LinesOfAStartAsync(MemoryLimit.Of(1024 * MiB), ("Concurrency:MaxRequests", "")).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(inferred, Is.EqualTo(new[] { (LogLevel.Information, Line("1024 MiB", 4, "inferred")) }));
            Assert.That(unlimited, Is.EqualTo(new[] { (LogLevel.Information, Line("none", 2, "default")) }));
            Assert.That(notKnown, Is.EqualTo(new[]
            {
                (LogLevel.Information, Line("not known (/sys/fs/cgroup/x: denied)", 2, "default")),
            }));
            Assert.That(configured, Is.EqualTo(new[] { (LogLevel.Information, Line("1024 MiB", 4, "configured", kbit: 64)) }));
            Assert.That(emptied, Is.EqualTo(inferred));
        }
    }

    /// <summary>The service runs with a count the estimate does not cover, and the Warning names what to
    /// change.</summary>
    [Test]
    public async Task AConfiguredCountPastTheEstimateIsAWarning()
    {
        var lines = await LinesOfAStartAsync(MemoryLimit.Of(512 * MiB), ("Concurrency:MaxRequests", "3")).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(lines[0], Is.EqualTo((LogLevel.Information, Line("512 MiB", 3, "configured"))));
            Assert.That(lines[1].Level, Is.EqualTo(LogLevel.Warning));
            Assert.That(lines[1].Text, Does.StartWith("The memory limit of 512 MiB is low for "
                + "Concurrency:MaxRequests=3, which takes 768 MiB by the service's estimate.")
                .And.Contain("lower the setting to 2"));
            Assert.That(lines, Has.Count.EqualTo(2));
        }
    }

    /// <summary>A limit under the estimate for one request is low for every count, so the Warning does not advise
    /// a lower one.</summary>
    [TestCase(null, 1, 256, "inferred")]
    [TestCase("1", 1, 256, "configured")]
    [TestCase("2", 2, 512, "configured")]
    public async Task ALimitUnderTheEstimateForOneRequestIsAWarning(string? configured, int count, int neededMiB, string origin)
    {
        var lines = await LinesOfAStartAsync(MemoryLimit.Of((256 * MiB) - 1),
            configured is null ? [] : [("Concurrency:MaxRequests", configured)]).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(lines[0], Is.EqualTo((LogLevel.Information, Line("255 MiB", count, origin))));
            Assert.That(lines[1].Level, Is.EqualTo(LogLevel.Warning));
            Assert.That(lines[1].Text, Does.StartWith($"The memory limit of 255 MiB is low: answering {count} request(s) "
                + $"at one time takes {neededMiB} MiB by the service's estimate.").And.Not.Contain("lower the setting"));
            Assert.That(lines, Has.Count.EqualTo(2));
        }
    }

    [TestCase(256, null)]
    [TestCase(512, null)]
    [TestCase(256, "1")]
    [TestCase(768, "3")]
    [TestCase(65536, "100")]
    public async Task ACountTheEstimateCoversIsNoWarning(int limitMiB, string? configured) =>
        Assert.That(await LinesOfAStartAsync(MemoryLimit.Of(limitMiB * MiB),
            configured is null ? [] : [("Concurrency:MaxRequests", configured)]).ConfigureAwait(false), Has.Count.EqualTo(1));

    /// <summary>Without a known limit there is no estimate to compare a configured count with.</summary>
    [Test]
    public async Task AConfiguredCountWithoutAKnownLimitIsNoWarning()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await LinesOfAStartAsync(MemoryLimit.None, ("Concurrency:MaxRequests", "100")).ConfigureAwait(false),
                Has.Count.EqualTo(1));
            Assert.That(await LinesOfAStartAsync(NotKnown, ("Concurrency:MaxRequests", "100")).ConfigureAwait(false),
                Has.Count.EqualTo(1));
        }
    }

    /// <summary>The inferred count is the one requests are held to, not a number of the log alone.</summary>
    [Test]
    public async Task TheLimitHoldsRequestsToTheInferredCount()
    {
        await using var app = TestHost.Build("Production",
            configure: builder => builder.Services.AddSingleton(MemoryLimit.Of(1024 * MiB)));
        Assert.That(app.Services.GetRequiredService<ConcurrencyLimit>().Limit, Is.EqualTo(4));
    }
}
