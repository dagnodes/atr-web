using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ATR.WebUI.ServiceInterface.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace ATR.WebUI.Tests;

/// <summary>The budget of requests itself: what it holds, how it fills, and that keys do not share one.</summary>
[TestFixture]
public sealed class RequestQuotaTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    private static RequestQuota Quota(FakeTimeProvider time, int limit = 120) =>
        new(Options.Create(new RequestQuotaOptions { RequestsPerMinute = limit }), time);

    private static bool Takes(RequestQuota quota, string key = "a") => quota.TryTake(key, out _, out _);

    private static TimeSpan? Wait(RequestQuota quota, string key = "a") =>
        quota.TryTake(key, out var retryAfter, out _) ? null : retryAfter;

    private static int Taken(RequestQuota quota, int requests, string key = "a") =>
        Enumerable.Range(0, requests).Count(_ => Takes(quota, key));

    [Test]
    public void ABudgetHoldsAsManyRequestsAsTheLimitAndNoQueue()
    {
        var quota = Quota(new FakeTimeProvider(Start));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Taken(quota, 120), Is.EqualTo(120));
            Assert.That(Wait(quota), Is.EqualTo(TimeSpan.FromMilliseconds(500)), "the time until one request is back");
            Assert.That(Wait(quota), Is.EqualTo(TimeSpan.FromMilliseconds(500)), "a refused request does not extend the wait");
        }
    }

    /// <summary>Requests come back one at a time, each after its share of the minute, not all at the minute's
    /// end.</summary>
    [Test]
    public void ABudgetFillsEvenly()
    {
        var time = new FakeTimeProvider(Start);
        var quota = Quota(time);
        Taken(quota, 120);
        using (Assert.EnterMultipleScope())
        {
            time.Advance(TimeSpan.FromMilliseconds(500) - TimeSpan.FromTicks(1));
            Assert.That(Wait(quota), Is.EqualTo(TimeSpan.FromTicks(1)), "one tick before a request is back");
            time.Advance(TimeSpan.FromTicks(1));
            Assert.That(Taken(quota, 2), Is.EqualTo(1), "one request is back, and one alone");
            time.Advance(TimeSpan.FromSeconds(10));
            Assert.That(Taken(quota, 30), Is.EqualTo(20), "ten seconds bring a sixth of the limit back");
        }
    }

    /// <summary>A budget left alone fills to the limit and no further, so an idle hour does not buy a burst above
    /// it.</summary>
    [Test]
    public void ABudgetNeverHoldsMoreThanTheLimit()
    {
        var time = new FakeTimeProvider(Start);
        var quota = Quota(time);
        Taken(quota, 50);
        time.Advance(TimeSpan.FromHours(1));
        Assert.That(Taken(quota, 200), Is.EqualTo(120));
    }

    /// <summary>A limit that does not divide the minute evenly still holds exactly that many requests, and a minute
    /// brings them all back.</summary>
    [TestCase(10)]
    [TestCase(7)]
    [TestCase(9999)]
    public void ALimitThatDoesNotDivideTheMinuteHoldsExactlyThatMany(int limit)
    {
        var time = new FakeTimeProvider(Start);
        var quota = Quota(time, limit);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Taken(quota, limit + 5), Is.EqualTo(limit));
            Assert.That(Wait(quota), Is.GreaterThan(TimeSpan.Zero).And.LessThanOrEqualTo(RequestQuota.Window / limit));
            time.Advance(RequestQuota.Window);
            Assert.That(Taken(quota, limit + 5), Is.EqualTo(limit));
        }
    }

    [Test]
    public void EachKeyHasABudgetOfItsOwn()
    {
        var quota = Quota(new FakeTimeProvider(Start), 10);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Taken(quota, 12, "a"), Is.EqualTo(10));
            Assert.That(Taken(quota, 12, "b"), Is.EqualTo(10), "a spent budget is its own key's");
            Assert.That(Takes(quota, "a"), Is.False);
        }
    }

    /// <summary>The caller logs a key past its budget when it is told to: for one refusal in a minute, however
    /// refusals and the requests that come back alternate. A key that overruns steadily has a request accepted
    /// every interval; a report for each of those would be a line for each.</summary>
    [Test]
    public void ARefusedKeyIsReportedOnceAMinute()
    {
        var time = new FakeTimeProvider(Start);
        var quota = Quota(time, 10);
        Taken(quota, 10);
        var reports = new List<bool>();
        void Refuse()
        {
            Assert.That(quota.TryTake("a", out _, out var report), Is.False);
            reports.Add(report);
        }

        Refuse();
        Refuse();
        // A request comes back, is taken, and the key is refused again: still the same minute.
        time.Advance(TimeSpan.FromSeconds(6));
        Assert.That(Takes(quota), Is.True);
        Refuse();
        time.Advance(TimeSpan.FromSeconds(54) - TimeSpan.FromTicks(1));
        Taken(quota, 20);
        Refuse();
        time.Advance(TimeSpan.FromTicks(1));
        Assert.That(Takes(quota), Is.True, "the request that came back at the minute");
        Refuse();
        Refuse();
        Assert.That(Taken(quota, 10, "b"), Is.EqualTo(10));
        Assert.That(quota.TryTake("b", out _, out var other), Is.False);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(reports, Is.EqualTo(new[] { true, false, false, false, true, false }));
            Assert.That(other, Is.True, "each key has its own minute");
        }
    }

    /// <summary>The budget counts on the monotonic clock: a host whose time is set forward gains no request, and
    /// one whose time is set back waits no longer.</summary>
    [Test]
    public void SettingTheHostsTimeNeitherFillsABudgetNorHoldsIt()
    {
        var clock = new SteppedClock();
        var quota = new RequestQuota(Options.Create(new RequestQuotaOptions()), clock);
        Taken(quota, 120);
        clock.Wall = clock.Wall.AddDays(1);
        var afterTheStepForward = Takes(quota);
        clock.Wall = clock.Wall.AddDays(-30);
        clock.Timestamp += TimeSpan.FromMilliseconds(500).Ticks;
        var afterHalfASecond = Taken(quota, 2);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterTheStepForward, Is.False);
            Assert.That(afterHalfASecond, Is.EqualTo(1));
        }
    }

    /// <summary>A clock whose wall time and monotonic time a test moves apart.</summary>
    private sealed class SteppedClock : TimeProvider
    {
        public DateTimeOffset Wall { get; set; } = Start;

        public long Timestamp { get; set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow() => Wall;

        public override long GetTimestamp() => Timestamp;
    }

    /// <summary>Requests that arrive together stay within the limit between them.</summary>
    [Test]
    public void CallersThatRunTogetherShareOneBudget()
    {
        var quota = Quota(new FakeTimeProvider(Start));
        var taken = 0;
        Parallel.For(0, 2000, _ =>
        {
            if (Takes(quota))
            {
                Interlocked.Increment(ref taken);
            }
        });
        Assert.That(taken, Is.EqualTo(120));
    }

    [Test]
    public void TheShippedLimitIs120AMinute() =>
        Assert.That(new RequestQuotaOptions().RequestsPerMinute, Is.EqualTo(120));

    [TestCase("9", false)]
    [TestCase("10", true)]
    [TestCase("10000", true)]
    [TestCase("10001", false)]
    [TestCase("many", false)]
    public async Task TheHostStartsWithALimitInsideItsRangeAlone(string value, bool starts)
    {
        await using var app = TestHost.Build("Production",
            configure: builder => builder.Configuration["Quota:RequestsPerMinute"] = value);
        if (starts)
        {
            await app.StartAsync().ConfigureAwait(false);
            await app.StopAsync().ConfigureAwait(false);
        }
        else
        {
            Assert.That(async () => await app.StartAsync().ConfigureAwait(false),
                Throws.InstanceOf<Exception>().With.Message.Contains("RequestsPerMinute"));
        }
    }
}

/// <summary>The budget at the gate, with a limit of 10 requests a minute and a clock the tests move: which requests
/// spend it, whose it is, and what the refusal looks like.</summary>
[TestFixture]
public sealed class RequestQuotaAccessTests
{
    private const int Limit = 10;
    private const string Cookie = "__Host-atr-session";
    private static readonly DateTimeOffset Start = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly string OtherKey = TestCredentials.NewKey();

    private FakeTimeProvider _time = null!;
    private CapturingLogger<AccessGate> _log = null!;
    private TestHost _host = null!;

    [SetUp]
    public async Task StartAsync()
    {
        _time = new FakeTimeProvider(Start);
        _log = new CapturingLogger<AccessGate>();
        var directory = TestCredentials.Write(
            TestCredentials.Line("tests", TestCredentials.ApiKey) + "\n" + TestCredentials.Line("other", OtherKey) + "\n",
            TestCredentials.SessionKey);
        _host = await TestHost.StartAsync("Production", configure: builder =>
        {
            builder.Configuration["CREDENTIALS_DIRECTORY"] = directory;
            builder.Configuration["Quota:RequestsPerMinute"] = "10";
            builder.Services.AddSingleton<TimeProvider>(_time);
            builder.Services.AddSingleton<ILogger<AccessGate>>(_log);
        }).ConfigureAwait(false);
    }

    [TearDown]
    public ValueTask StopAsync() => _host.DisposeAsync();

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? apiKey = null,
        string? cookie = null, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (apiKey is not null)
        {
            request.Headers.Add("X-Api-Key", apiKey);
        }

        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Origin", TestHost.Origin);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await _host.Anonymous.SendAsync(request).ConfigureAwait(false);
    }

    private Task<HttpResponseMessage> GetAsync(string path = "/api/overview", string? apiKey = null, string? cookie = null) =>
        SendAsync(HttpMethod.Get, path, apiKey, cookie);

    private Task<HttpResponseMessage> SignInAsync(string apiKey) =>
        SendAsync(HttpMethod.Post, "/api/session", body: new { apiKey });

    private static string? SetCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.Single(value => value.StartsWith(Cookie + "=", StringComparison.Ordinal))
            : null;

    /// <summary>Sends <paramref name="requests"/> requests with the key and returns how many were answered 200.</summary>
    private async Task<int> SpendAsync(int requests, string apiKey, string path = "/api/overview")
    {
        var accepted = 0;
        for (var request = 0; request < requests; request++)
        {
            using var response = await GetAsync(path, apiKey).ConfigureAwait(false);
            accepted += response.StatusCode == HttpStatusCode.OK ? 1 : 0;
        }

        return accepted;
    }

    private static async Task AssertThrottledAsync(HttpResponseMessage response, int retryAfterSeconds)
    {
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests), text);
        using var document = JsonDocument.Parse(text);
        Assert.That(document.RootElement.EnumerateObject().Select(property => property.Name),
            Is.EqualTo(new[] { "responseStatus" }));
        var status = document.RootElement.GetProperty("responseStatus");
        Assert.That(status.GetProperty("errorCode").GetString(), Is.EqualTo("QuotaExceeded"));
        Assert.That(status.GetProperty("meta").GetProperty("traceId").GetString(), Is.Not.Empty);
        Assert.That(response.Headers.RetryAfter?.Delta, Is.EqualTo(TimeSpan.FromSeconds(retryAfterSeconds)));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        Assert.That(response.Headers.GetValues("X-Content-Type-Options"), Is.EqualTo(new[] { "nosniff" }));
        Assert.That(response.Headers.Contains("Strict-Transport-Security"), Is.True);
        Assert.That(response.Headers.Contains("Content-Security-Policy"), Is.True);
    }

    [Test]
    public async Task AKeysRequestsPastItsBudgetAre429UntilOneIsBack()
    {
        Assert.That(await SpendAsync(Limit, TestCredentials.ApiKey).ConfigureAwait(false), Is.EqualTo(Limit));
        using var refused = await GetAsync(apiKey: TestCredentials.ApiKey).ConfigureAwait(false);
        // A request is back after 6 seconds; Retry-After is whole seconds, rounded up.
        _time.Advance(TimeSpan.FromMilliseconds(5500));
        using var early = await GetAsync(apiKey: TestCredentials.ApiKey).ConfigureAwait(false);
        _time.Advance(TimeSpan.FromMilliseconds(500));
        using var back = await GetAsync(apiKey: TestCredentials.ApiKey).ConfigureAwait(false);
        using var spentAgain = await GetAsync(apiKey: TestCredentials.ApiKey).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            await AssertThrottledAsync(refused, 6).ConfigureAwait(false);
            await AssertThrottledAsync(early, 1).ConfigureAwait(false);
            Assert.That(back.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            await AssertThrottledAsync(spentAgain, 6).ConfigureAwait(false);
        }
    }

    /// <summary>The budget is the key's on every route under <c>/api</c>, a route that does not exist included.</summary>
    [Test]
    public async Task AnUnknownRouteSpendsTheBudgetToo()
    {
        for (var request = 0; request < Limit; request++)
        {
            using var missing = await GetAsync("/api/x", TestCredentials.ApiKey).ConfigureAwait(false);
            Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }

        using var refused = await GetAsync("/api/x", TestCredentials.ApiKey).ConfigureAwait(false);
        using var report = await GetAsync("/api/reports", TestCredentials.ApiKey).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            await AssertThrottledAsync(refused, 6).ConfigureAwait(false);
            await AssertThrottledAsync(report, 6).ConfigureAwait(false);
        }
    }

    /// <summary>What carries no accepted credential spends nothing: a request without one, a refused key, a session
    /// that is not one, a sign-in body outside its form, the client's files and <c>/up</c>.</summary>
    [Test]
    public async Task ARequestWithoutAnAcceptedCredentialSpendsNoBudget()
    {
        for (var request = 0; request < 3; request++)
        {
            using var anonymous = await GetAsync().ConfigureAwait(false);
            using var refusedKey = await GetAsync(apiKey: TestCredentials.NewKey()).ConfigureAwait(false);
            using var notASession = await GetAsync(cookie: Cookie + "=abc").ConfigureAwait(false);
            using var malformed = await SendAsync(HttpMethod.Post, "/api/session", body: new { key = "x" }).ConfigureAwait(false);
            using var up = await GetAsync("/up", TestCredentials.ApiKey).ConfigureAwait(false);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(anonymous.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
                Assert.That(refusedKey.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
                Assert.That(notASession.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
                Assert.That(malformed.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That(up.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            }
        }

        Assert.That(await SpendAsync(Limit + 1, TestCredentials.ApiKey).ConfigureAwait(false), Is.EqualTo(Limit));
    }

    [Test]
    public async Task TwoKeysHaveSeparateBudgets()
    {
        Assert.That(await SpendAsync(Limit + 1, TestCredentials.ApiKey).ConfigureAwait(false), Is.EqualTo(Limit));
        Assert.That(await SpendAsync(Limit + 1, OtherKey).ConfigureAwait(false), Is.EqualTo(Limit));
    }

    /// <summary>A script and a browser that use one key share its budget: the sign-in is one request of it, and so
    /// is each request of the session.</summary>
    [Test]
    public async Task AKeySharesItsBudgetWithItsSessions()
    {
        using var signIn = await SignInAsync(TestCredentials.ApiKey).ConfigureAwait(false);
        Assert.That(signIn.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var cookie = SetCookie(signIn)!.Split(';')[0];
        for (var request = 0; request < 4; request++)
        {
            using var session = await GetAsync(cookie: cookie).ConfigureAwait(false);
            Assert.That(session.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        // The sign-in and four requests of the session have left five.
        Assert.That(await SpendAsync(Limit, TestCredentials.ApiKey).ConfigureAwait(false), Is.EqualTo(5));
        using var throttledSession = await GetAsync(cookie: cookie).ConfigureAwait(false);
        using var otherKey = await GetAsync(apiKey: OtherKey).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            await AssertThrottledAsync(throttledSession, 6).ConfigureAwait(false);
            Assert.That(otherKey.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }
    }

    /// <summary>A sign-in with a key of the file whose budget is spent sets no cookie, and is told apart from the
    /// 429 of refused keys by its code.</summary>
    [Test]
    public async Task ASignInPastTheBudgetSetsNoCookie()
    {
        await SpendAsync(Limit, TestCredentials.ApiKey).ConfigureAwait(false);
        using var signIn = await SignInAsync(TestCredentials.ApiKey).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            await AssertThrottledAsync(signIn, 6).ConfigureAwait(false);
            Assert.That(SetCookie(signIn), Is.Null);
        }

        // The accepted key was not counted as a refused one.
        _time.Advance(TimeSpan.FromSeconds(6));
        using var later = await SignInAsync(TestCredentials.ApiKey).ConfigureAwait(false);
        Assert.That(later.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    /// <summary>A session in the second half of its idle timeout is renewed by a request that is answered, not by
    /// one the budget refuses: a page that polls past its budget does not keep its session alive that way.</summary>
    [Test]
    public async Task AThrottledRequestDoesNotRenewTheSession()
    {
        using var signIn = await SignInAsync(TestCredentials.ApiKey).ConfigureAwait(false);
        var cookie = SetCookie(signIn)!.Split(';')[0];
        _time.Advance(TimeSpan.FromDays(16));
        await SpendAsync(Limit, TestCredentials.ApiKey).ConfigureAwait(false);
        using var throttled = await GetAsync(cookie: cookie).ConfigureAwait(false);
        _time.Advance(TimeSpan.FromSeconds(6));
        using var answered = await GetAsync(cookie: cookie).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            await AssertThrottledAsync(throttled, 6).ConfigureAwait(false);
            Assert.That(SetCookie(throttled), Is.Null);
            Assert.That(answered.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(SetCookie(answered), Is.Not.Null, "the control: the same session is renewed once it is answered");
        }
    }

    [Test]
    public async Task ASignOutIsAnsweredWhileTheKeyIsThrottled()
    {
        using var signIn = await SignInAsync(TestCredentials.ApiKey).ConfigureAwait(false);
        var cookie = SetCookie(signIn)!.Split(';')[0];
        await SpendAsync(Limit, TestCredentials.ApiKey).ConfigureAwait(false);
        using var throttled = await GetAsync(cookie: cookie).ConfigureAwait(false);
        using var signOut = await SendAsync(HttpMethod.Delete, "/api/session", cookie: cookie).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(throttled.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
            Assert.That(signOut.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(SetCookie(signOut), Does.StartWith(Cookie + "=;"));
        }
    }

    /// <summary>An open session keeps working while refused keys have stopped every key check, and spends its key's
    /// budget as at any other time.</summary>
    [Test]
    public async Task ASessionWorksWhileKeyChecksAreStopped()
    {
        using var signIn = await SignInAsync(TestCredentials.ApiKey).ConfigureAwait(false);
        var cookie = SetCookie(signIn)!.Split(';')[0];
        for (var attempt = 0; attempt < FailedAttempts.Limit; attempt++)
        {
            using var refused = await GetAsync(apiKey: TestCredentials.NewKey()).ConfigureAwait(false);
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        using var header = await GetAsync(apiKey: TestCredentials.ApiKey).ConfigureAwait(false);
        using var session = await GetAsync(cookie: cookie).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(header.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
            using var document = JsonDocument.Parse(await header.Content.ReadAsStringAsync().ConfigureAwait(false));
            Assert.That(document.RootElement.GetProperty("responseStatus").GetProperty("errorCode").GetString(),
                Is.EqualTo("TooManyRequests"), "refused keys, not the budget");
            Assert.That(session.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }
    }

    /// <summary>A key past its budget writes one line a minute, by name and prefix: not one for each refused
    /// request, and not one for each request that came back and was taken in between, which a steady overrun
    /// does every interval.</summary>
    [Test]
    public async Task AKeyPastItsBudgetIsLoggedOnceAMinute()
    {
        await SpendAsync(Limit + 20, TestCredentials.ApiKey).ConfigureAwait(false);
        var afterTheBurst = Lines().Count;
        // A steady overrun: three requests a second, of which one every six seconds is answered.
        for (var second = 1; second < 60; second++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await SpendAsync(3, TestCredentials.ApiKey).ConfigureAwait(false);
        }

        var insideTheMinute = Lines().Count;
        _time.Advance(TimeSpan.FromSeconds(1));
        await SpendAsync(3, TestCredentials.ApiKey).ConfigureAwait(false);
        var lines = Lines();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterTheBurst, Is.EqualTo(1));
            Assert.That(insideTheMinute, Is.EqualTo(1));
            Assert.That(lines, Has.Count.EqualTo(2));
            Assert.That(lines[0], Does.Contain("API key tests, prefix " + TestCredentials.PrefixOf(TestCredentials.ApiKey)));
            Assert.That(_log.Lines.Select(line => line.Text), Has.None.Contains(TestCredentials.ApiKey[13..]));
        }

        List<string> Lines() => [.. _log.Lines.Select(line => line.Text)
            .Where(text => text.Contains("is past its budget of 10 requests a minute", StringComparison.Ordinal))];
    }
}
