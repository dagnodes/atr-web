using ATR.WebUI.ServiceInterface.Access;
using Microsoft.Extensions.Time.Testing;

namespace ATR.WebUI.Tests;

[TestFixture]
public sealed class FailedAttemptsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    private static bool Fails(FailedAttempts failures) => failures.TryBegin(out _, out _);

    private static TimeSpan? Wait(FailedAttempts failures) =>
        failures.TryBegin(out _, out var retryAfter) ? null : retryAfter;

    [Test]
    public void TheCheckAfterTheLimitWaitsUntilTheOldestFailureIsAMinuteOld()
    {
        var time = new FakeTimeProvider(Start);
        var failures = new FailedAttempts(time);
        for (var attempt = 0; attempt < FailedAttempts.Limit; attempt++)
        {
            Assert.That(Fails(failures), Is.True);
            time.Advance(TimeSpan.FromSeconds(1));
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Wait(failures), Is.EqualTo(TimeSpan.FromSeconds(50)));
            time.Advance(TimeSpan.FromSeconds(49));
            Assert.That(Wait(failures), Is.EqualTo(TimeSpan.FromSeconds(1)), "a refused check does not extend the wait");
            time.Advance(TimeSpan.FromSeconds(1));
            Assert.That(Wait(failures), Is.Null, "the first failure is a minute old and one check begins");
            Assert.That(Wait(failures), Is.EqualTo(TimeSpan.FromSeconds(1)), "the second failure is a second younger");
        }
    }

    /// <summary>The window moves with the clock: failures late in one minute still count early in the next, so no
    /// 60 seconds hold more than the limit. A window that restarted on the minute would let 20 through here.</summary>
    [Test]
    public void FailuresOnBothSidesOfAMinuteBoundaryShareOneLimit()
    {
        var time = new FakeTimeProvider(Start);
        var failures = new FailedAttempts(time);
        Assert.That(Fails(failures), Is.True, "one failure opens the first minute");
        time.Advance(TimeSpan.FromSeconds(58));
        var late = Enumerable.Range(0, FailedAttempts.Limit).Count(_ => Fails(failures));
        time.Advance(TimeSpan.FromSeconds(3));
        var early = Enumerable.Range(0, FailedAttempts.Limit).Count(_ => Fails(failures));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(late, Is.EqualTo(FailedAttempts.Limit - 1));
            Assert.That(early, Is.EqualTo(1), "the minute's first failure has left the window, and the nine late ones have not");
            Assert.That(Wait(failures), Is.EqualTo(TimeSpan.FromSeconds(57)));
        }
    }

    [Test]
    public void AcceptedChecksDoNotCount()
    {
        var failures = new FailedAttempts(new FakeTimeProvider(Start));
        for (var check = 0; check < 10 * FailedAttempts.Limit; check++)
        {
            Assert.That(failures.TryBegin(out var attempt, out _), Is.True);
            failures.Succeeded(attempt);
        }
    }

    /// <summary>A check counts from the moment it begins, so checks in flight together stay within the limit.</summary>
    [Test]
    public void ChecksBegunTogetherStayWithinTheLimit()
    {
        var failures = new FailedAttempts(new FakeTimeProvider(Start));
        var begun = Enumerable.Range(0, FailedAttempts.Limit + 5).Count(_ => Fails(failures));
        Assert.That(begun, Is.EqualTo(FailedAttempts.Limit));
    }

    /// <summary>A check that accepts its key a minute after it began takes back its own count, which has left the
    /// window by then, and not the count of a failure that came after it.</summary>
    [Test]
    public void ASuccessTakesBackItsOwnCheckAlone()
    {
        var time = new FakeTimeProvider(Start);
        var failures = new FailedAttempts(time);
        Assert.That(failures.TryBegin(out var slow, out _), Is.True);
        time.Advance(FailedAttempts.Window);
        var later = Enumerable.Range(0, FailedAttempts.Limit).Count(_ => Fails(failures));
        failures.Succeeded(slow);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(later, Is.EqualTo(FailedAttempts.Limit));
            Assert.That(Wait(failures), Is.EqualTo(FailedAttempts.Window), "the ten later failures all still count");
        }
    }

    [Test]
    public void ASuccessInsideTheWindowFreesItsPlace()
    {
        var failures = new FailedAttempts(new FakeTimeProvider(Start));
        Assert.That(failures.TryBegin(out var accepted, out _), Is.True);
        var others = Enumerable.Range(0, FailedAttempts.Limit).Count(_ => Fails(failures));
        failures.Succeeded(accepted);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(others, Is.EqualTo(FailedAttempts.Limit - 1));
            Assert.That(Fails(failures), Is.True, "the accepted check's place");
            Assert.That(Fails(failures), Is.False);
        }
    }

    /// <summary>The window is measured on the monotonic clock: a host time set back or forward neither holds the
    /// failures in their places nor takes them out.</summary>
    [Test]
    public void SettingTheHostTimeDoesNotMoveTheWindow()
    {
        var time = new SettableTime { Now = Start };
        var failures = new FailedAttempts(time);
        var begun = Enumerable.Range(0, FailedAttempts.Limit).Count(_ => Fails(failures));
        time.Now = Start.AddHours(-1);
        var afterSetBack = Fails(failures);
        time.Now = Start.AddHours(1);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(begun, Is.EqualTo(FailedAttempts.Limit));
            Assert.That(afterSetBack, Is.False);
            Assert.That(Fails(failures), Is.False);
        }
    }

    /// <summary>A check that reaches the clock first and the count second still counts the check that ran in between.
    /// When the clock was read before the lock was taken, the first check held the earlier time, took the other's
    /// entry for one from a clock since set back, and removed it.</summary>
    [Test]
    public void ACheckOvertakenByAnotherCountsBoth()
    {
        var time = new OvertakenTime();
        var failures = new FailedAttempts(time);
        using var overtaken = new ManualResetEventSlim();
        time.OnFirstRead = () =>
        {
            var other = new Thread(() =>
            {
                Fails(failures);
                overtaken.Set();
            });
            other.Start();
            // With the clock read under the lock the other check waits for this one, and the wait here runs out.
            overtaken.Wait(TimeSpan.FromMilliseconds(200));
        };

        Assert.That(Fails(failures), Is.True);
        Assert.That(overtaken.Wait(TimeSpan.FromSeconds(30)), Is.True);
        var later = Enumerable.Range(0, FailedAttempts.Limit).Count(_ => Fails(failures));
        Assert.That(later, Is.EqualTo(FailedAttempts.Limit - 2));
    }

    // FakeTimeProvider does not go back. The timestamp stays the real monotonic clock's.
    private sealed class SettableTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    // Timestamps in the order of the reads; the first read runs OnFirstRead before it returns.
    private sealed class OvertakenTime : TimeProvider
    {
        private long _reads;

        public Action? OnFirstRead { get; set; }

        public override long GetTimestamp()
        {
            var read = Interlocked.Increment(ref _reads);
            if (read == 1)
            {
                OnFirstRead?.Invoke();
            }

            return read;
        }

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());
    }
}
