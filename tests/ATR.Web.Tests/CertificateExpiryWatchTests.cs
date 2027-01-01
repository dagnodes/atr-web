using ATR.Web.Eye;
using ATR.Web.Platform.Access;
using ATR.Web.Platform.Configure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace ATR.Web.Tests;

/// <summary>The daily check of the loaded chain's end: silent until the last 30 days, a warning on each day inside
/// them, an error from the end on, and nothing once the service has stopped.</summary>
[TestFixture]
public sealed class CertificateExpiryWatchTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    // The chain's earliest end is the leaf's: the test root is valid as long.
    private static readonly DateTimeOffset End = TestPki.Until;

    private static (LogLevel Level, string Text)? CheckAt(DateTimeOffset now)
    {
        using var certificate = ServerCertificates.Load(TestCredentials.Tls,
            new TlsHostPolicy(["atr-eye.localhost"], "atr-eye.localhost"), development: false, End.AddDays(-100),
            missingCertificateHint: "");
        var logger = new CapturingLogger<Tls.CertificateExpiryWatch>();
        using var watch = new Tls.CertificateExpiryWatch(certificate, new FakeTimeProvider(now), logger);
        watch.CheckExpiry();
        return logger.Lines.Count == 0 ? null : logger.Lines.Single();
    }

    [Test]
    public void TheCheckIsSilentUntilTheLast30Days()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(CheckAt(End.AddDays(-400)), Is.Null);
            Assert.That(CheckAt(End.AddDays(-30)), Is.Null, "30 days left to the tick");
        }
    }

    [Test]
    public void TheCheckWarnsInsideTheLast30Days()
    {
        var first = CheckAt(End.AddDays(-30).AddTicks(1));
        var last = CheckAt(End.AddTicks(-1));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(first?.Level, Is.EqualTo(LogLevel.Warning));
            Assert.That(first?.Text, Does.Contain("0-self-signed.cert has 29 days left").And.Contain("2040-01-01 00:00:00Z"));
            Assert.That(last?.Level, Is.EqualTo(LogLevel.Warning));
            Assert.That(last?.Text, Does.Contain("has 0 days left"));
        }
    }

    /// <summary>A certificate is valid up to and not including its end, as the start checks count it.</summary>
    [Test]
    public void TheCheckReportsAnErrorFromTheEndOn()
    {
        var atTheEnd = CheckAt(End);
        var later = CheckAt(End.AddDays(40));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(atTheEnd?.Level, Is.EqualTo(LogLevel.Error));
            Assert.That(atTheEnd?.Text, Does.Contain("0-self-signed.cert ended at 2040-01-01 00:00:00Z"));
            Assert.That(later?.Level, Is.EqualTo(LogLevel.Error));
        }
    }

    /// <summary>The chain's earliest end counts, here an intermediate's that ends before its leaf.</summary>
    [Test]
    public void TheCheckCountsToTheEarliestEndOfTheChain()
    {
        var root = TestPki.Root("Expiry Test Root");
        var intermediate = TestPki.Intermediate(root, "Expiry Test Intermediate", until: End.AddDays(-50));
        var leaf = TestPki.Leaf(intermediate, ["atr-eye.localhost"]);
        using var certificate = ServerCertificates.Load(
            TestPki.TlsFilesOf(TestPki.Files("50-operator", leaf, [intermediate], root)),
            new TlsHostPolicy(["atr-eye.localhost"], "atr-eye.localhost"), development: false, End.AddDays(-100),
            missingCertificateHint: "");
        var logger = new CapturingLogger<Tls.CertificateExpiryWatch>();
        using var watch = new Tls.CertificateExpiryWatch(certificate, new FakeTimeProvider(End.AddDays(-60)), logger);
        watch.CheckExpiry();
        Assert.That(logger.Lines.Single().Text, Does.Contain("50-operator.cert has 10 days left"));
    }

    /// <summary>The watch as the host runs it: nothing at the start, whose own line covers that moment, one check
    /// for each day that passes, and none after the service has stopped.</summary>
    [Test]
    public async Task TheHostChecksOnceADayUntilItStops()
    {
        var logger = new CapturingLogger<Tls.CertificateExpiryWatch>();
        var time = new FakeTimeProvider(End.AddDays(-2).AddHours(-1));
        await using var app = TestHost.Build("Production", configure: builder =>
        {
            builder.Services.AddSingleton<TimeProvider>(time);
            builder.Services.AddSingleton<ILogger<Tls.CertificateExpiryWatch>>(logger);
        });
        await app.StartAsync().ConfigureAwait(false);
        Assert.That(logger.Lines, Is.Empty, "the start's own line reports the first moment");

        // A fake clock fires the timer once for each period a step covers, so the test steps a day at a time.
        time.Advance(TimeSpan.FromHours(23));
        time.Advance(TimeSpan.FromHours(1));
        await LinesAsync(logger, 1).ConfigureAwait(false);
        time.Advance(Tls.CertificateExpiryWatch.Period);
        await LinesAsync(logger, 2).ConfigureAwait(false);
        time.Advance(Tls.CertificateExpiryWatch.Period);
        await LinesAsync(logger, 3).ConfigureAwait(false);

        await app.StopAsync().ConfigureAwait(false);
        var watch = app.Services.GetServices<IHostedService>().OfType<Tls.CertificateExpiryWatch>().Single();
        time.Advance(TimeSpan.FromDays(3));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(watch.ExecuteTask?.IsCompletedSuccessfully, Is.True, "the watch ended with the service");
            Assert.That(logger.Lines.Select(line => line.Level),
                Is.EqualTo(new[] { LogLevel.Warning, LogLevel.Warning, LogLevel.Error }));
            Assert.That(logger.Lines[0].Text, Does.Contain("has 1 days left"));
            Assert.That(logger.Lines[1].Text, Does.Contain("has 0 days left"));
            Assert.That(logger.Lines[2].Text, Does.Contain("ended at"));
        }
    }

    /// <summary>A certificate drawn at start changes at the next start, so nothing watches its end.</summary>
    [Test]
    public async Task ACertificateDrawnAtStartIsNotWatched()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Configuration["Snapshots:Root"] = RepositoryPaths.Fixture("clean");
        builder.Configuration["CREDENTIALS_DIRECTORY"] = TestCredentials.Directory;
        await using var app = Program.Build(builder);
        await app.StartAsync().ConfigureAwait(false);
        var watch = app.Services.GetServices<IHostedService>().OfType<Tls.CertificateExpiryWatch>().Single();
        // The host runs the watch on another thread, so its end is awaited, not read at once.
        await watch.ExecuteTask!.WaitAsync(Wait).ConfigureAwait(false);
        Assert.That(watch.ExecuteTask.IsCompletedSuccessfully, Is.True);
        await app.StopAsync().ConfigureAwait(false);
    }

    /// <summary>Waits until the watch has logged <paramref name="count"/> lines: its check runs on another thread
    /// than the one that moved the clock.</summary>
    private static async Task LinesAsync(CapturingLogger<Tls.CertificateExpiryWatch> logger, int count)
    {
        using var timeout = new CancellationTokenSource(Wait);
        while (logger.Lines.Count < count)
        {
            await Task.Delay(10, timeout.Token).ConfigureAwait(false);
        }

        Assert.That(logger.Lines, Has.Count.EqualTo(count));
    }
}
