using ATR.WebUI.ServiceInterface.Access;
using Microsoft.Extensions.Time.Testing;

namespace ATR.WebUI.Tests;

[TestFixture]
public sealed class FailedAttemptsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public void TheCheckAfterTheLimitWaitsForTheRestOfTheWindow()
    {
        var time = new FakeTimeProvider(Start);
        var failures = new FailedAttempts(time);
        for (var attempt = 0; attempt < FailedAttempts.Limit; attempt++)
        {
            Assert.That(failures.Admit(), Is.Null);
            time.Advance(TimeSpan.FromSeconds(1));
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(failures.Admit(), Is.EqualTo(TimeSpan.FromSeconds(50)));
            time.Advance(TimeSpan.FromSeconds(49));
            Assert.That(failures.Admit(), Is.EqualTo(TimeSpan.FromSeconds(1)), "a refused check does not extend the wait");
            time.Advance(TimeSpan.FromSeconds(1));
            Assert.That(failures.Admit(), Is.Null, "the next window");
        }
    }

    [Test]
    public void AcceptedChecksDoNotCount()
    {
        var failures = new FailedAttempts(new FakeTimeProvider(Start));
        for (var attempt = 0; attempt < 10 * FailedAttempts.Limit; attempt++)
        {
            Assert.That(failures.Admit(), Is.Null);
            failures.Succeeded();
        }
    }

    /// <summary>A check counts from the moment it is admitted, so checks in flight together stay within the limit.</summary>
    [Test]
    public void ChecksAdmittedTogetherStayWithinTheLimit()
    {
        var failures = new FailedAttempts(new FakeTimeProvider(Start));
        var admitted = Enumerable.Range(0, FailedAttempts.Limit + 5).Count(_ => failures.Admit() is null);
        Assert.That(admitted, Is.EqualTo(FailedAttempts.Limit));
    }

    /// <summary>A window that starts after now would otherwise refuse checks until the clock caught up with it.</summary>
    [Test]
    public void AClockSetBackStartsANewWindow()
    {
        var time = new SettableTime { Now = Start };
        var failures = new FailedAttempts(time);
        for (var attempt = 0; attempt < FailedAttempts.Limit; attempt++)
        {
            failures.Admit();
        }

        time.Now = Start.AddHours(-1);
        Assert.That(failures.Admit(), Is.Null);
    }

    // FakeTimeProvider does not go back.
    private sealed class SettableTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
