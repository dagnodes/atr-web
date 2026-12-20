using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ATR.Web.Platform.Access;
using ATR.Web.Platform.Configure;
using ATR.Web.Platform.Endpoints;
using ATR.Web.ServiceModel.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace ATR.Web.Tests;

/// <summary>
/// The count of requests answered at one time, at 2 and under a clock the tests move: which requests take a place,
/// the order of the ones that wait, the refusal after the wait, and what gives a place back. A probe endpoint holds
/// its place until the test lets it answer, and a test reads how many requests wait from the limit itself, so no
/// test tells a waiting request from a slow one by a delay.
/// </summary>
[TestFixture]
public sealed class ConcurrencyLimitTests
{
    private const int Limit = 2;
    private const string Held = "/api/probe/held";
    private static readonly DateTimeOffset Start = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    // Every wait of a test is bounded, so a request that is never answered fails the test instead of the run.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private FakeTimeProvider _time = null!;
    private CapturingLogger<ConcurrencyLimit> _log = null!;
    private HeldProbe _probe = null!;
    private TestHost _host = null!;

    [SetUp]
    public async Task StartAsync()
    {
        _time = new FakeTimeProvider(Start);
        _log = new CapturingLogger<ConcurrencyLimit>();
        _probe = new HeldProbe();
        _host = await TestHost.StartAsync("Production", _probe.Map, builder =>
        {
            builder.Configuration["Concurrency:MaxRequests"] = "2";
            builder.Services.AddSingleton<TimeProvider>(_time);
            builder.Services.AddSingleton<ILogger<ConcurrencyLimit>>(_log);
        }).ConfigureAwait(false);
    }

    /// <summary>The host's limit, which its container owns.</summary>
    private ConcurrencyLimit Places => _host.Server.Services.GetRequiredService<ConcurrencyLimit>();

    [TearDown]
    public async Task StopAsync()
    {
        _probe.ReleaseAll();
        await _host.DisposeAsync().ConfigureAwait(false);
    }

    private Task<HttpResponseMessage> GetAsync(string path, CancellationToken cancellationToken = default) =>
        _host.Client.GetAsync(new Uri(path, UriKind.Relative), cancellationToken);

    /// <summary>Sends a request to the held probe and returns once its handler runs, which is once it has
    /// a place.</summary>
    private async Task<(Task<HttpResponseMessage> Response, TaskCompletionSource Release)> HoldAsync(string name)
    {
        var response = GetAsync(Held + "?name=" + name);
        return (response, await _probe.EnteredAsync(name).WaitAsync(Patience).ConfigureAwait(false));
    }

    /// <summary>Sends a request and returns once it waits for a place.</summary>
    private async Task<Task<HttpResponseMessage>> SendAndWaitForQueueAsync(string path, int waiting,
        CancellationToken cancellationToken = default)
    {
        var response = GetAsync(path, cancellationToken);
        await WaitUntilAsync(() => Places.QueuedRequestCount == waiting).ConfigureAwait(false);
        return response;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var patience = new CancellationTokenSource(Patience);
        while (!condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(5), patience.Token).ConfigureAwait(false);
        }
    }

    private static async Task<HttpStatusCode> StatusOfAsync(Task<HttpResponseMessage> pending)
    {
        using var response = await pending.WaitAsync(Patience).ConfigureAwait(false);
        return response.StatusCode;
    }

    private List<string> BusyLines() => [.. _log.Lines.Select(line => line.Text)
        .Where(text => text.Contains("answers 2 requests at one time", StringComparison.Ordinal))];

    [Test]
    public async Task AsManyRequestsAreAnsweredAtOneTimeAsTheLimitAndTheRestWaitTheirTurn()
    {
        var first = await HoldAsync("first").ConfigureAwait(false);
        var second = await HoldAsync("second").ConfigureAwait(false);
        var third = await SendAndWaitForQueueAsync(Held + "?name=third", waiting: 1).ConfigureAwait(false);
        var fourth = await SendAndWaitForQueueAsync(Held + "?name=fourth", waiting: 2).ConfigureAwait(false);
        Assert.That(_probe.Entered, Is.EqualTo(new[] { "first", "second" }), "two have a place and two wait");

        first.Release.SetResult();
        var thirdRelease = await _probe.EnteredAsync("third").WaitAsync(Patience).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await StatusOfAsync(first.Response).ConfigureAwait(false), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(_probe.Entered, Is.EqualTo(new[] { "first", "second", "third" }),
                "the request that waited longest takes the place that came back");
            Assert.That(Places.QueuedRequestCount, Is.EqualTo(1));
        }

        second.Release.SetResult();
        var fourthRelease = await _probe.EnteredAsync("fourth").WaitAsync(Patience).ConfigureAwait(false);
        thirdRelease.SetResult();
        fourthRelease.SetResult();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await StatusOfAsync(second.Response).ConfigureAwait(false), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await StatusOfAsync(third).ConfigureAwait(false), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await StatusOfAsync(fourth).ConfigureAwait(false), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(BusyLines(), Is.Empty, "a request that waited and was answered is not a line");
        }
    }

    /// <summary>The refusal is the endpoint's envelope with the code of its own, and the place that comes back
    /// afterwards is there for the next request: the request that was refused did not keep its turn.</summary>
    [Test]
    public async Task ARequestWithoutAPlaceAfterTenSecondsIsA503ServiceBusy()
    {
        var first = await HoldAsync("first").ConfigureAwait(false);
        await HoldAsync("second").ConfigureAwait(false);
        var third = await SendAndWaitForQueueAsync(Held + "?name=third", waiting: 1).ConfigureAwait(false);

        // The clock's timer ends the wait inside Advance, on this thread, so the count is read after it.
        _time.Advance(TimeSpan.FromSeconds(10) - TimeSpan.FromTicks(1));
        Assert.That(Places.QueuedRequestCount, Is.EqualTo(1), "one tick before the wait ends");

        _time.Advance(TimeSpan.FromTicks(1));
        using var response = await third.WaitAsync(Patience).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        using var document = JsonDocument.Parse(text);
        var status = document.RootElement.GetProperty("responseStatus");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable), text);
            Assert.That(document.RootElement.EnumerateObject().Select(property => property.Name),
                Is.EqualTo(new[] { "responseStatus" }));
            Assert.That(status.GetProperty("errorCode").GetString(), Is.EqualTo("ServiceBusy"));
            Assert.That(status.GetProperty("message").GetString(), Does.Contain("Retry-After"));
            Assert.That(status.GetProperty("meta").GetProperty("traceId").GetString(), Is.Not.Empty);
            Assert.That(response.Headers.RetryAfter?.Delta, Is.EqualTo(TimeSpan.FromSeconds(5)));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(response.Headers.GetValues("X-Content-Type-Options"), Is.EqualTo(new[] { "nosniff" }));
            Assert.That(response.Headers.Contains("Strict-Transport-Security"), Is.True);
            Assert.That(_probe.Entered, Is.EqualTo(new[] { "first", "second" }), "the handler did not run");
            Assert.That(Places.QueuedRequestCount, Is.Zero);
        }

        first.Release.SetResult();
        await HoldAsync("fourth").ConfigureAwait(false);
    }

    [Test]
    public async Task AClientThatLeavesWhileItsRequestWaitsTakesNoPlace()
    {
        var first = await HoldAsync("first").ConfigureAwait(false);
        await HoldAsync("second").ConfigureAwait(false);
        using var leaving = new CancellationTokenSource();
        var third = await SendAndWaitForQueueAsync(Held + "?name=third", waiting: 1, leaving.Token).ConfigureAwait(false);

        await leaving.CancelAsync().ConfigureAwait(false);
        Assert.That(async () => await third.WaitAsync(Patience).ConfigureAwait(false),
            Throws.InstanceOf<OperationCanceledException>());
        await WaitUntilAsync(() => Places.QueuedRequestCount == 0).ConfigureAwait(false);

        first.Release.SetResult();
        await HoldAsync("fourth").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(_probe.Entered, Is.EqualTo(new[] { "first", "second", "fourth" }));
            Assert.That(BusyLines(), Is.Empty);
        }
    }

    /// <summary>The limit by itself, with one place: what runs is counted, and a context's response shows
    /// whether a refusal was written to it.</summary>
    private static ConcurrencyLimit OnePlace() => new(
        Options.Create(new ConcurrencyLimitOptions { MaxRequests = 1 }), new FakeTimeProvider(Start),
        NullLogger<ConcurrencyLimit>.Instance);

    private static DefaultHttpContext RequestOf(CancellationToken requestAborted) => new()
    {
        RequestAborted = requestAborted,
        Response = { Body = new MemoryStream() },
    };

    private static bool IsUnanswered(DefaultHttpContext context) =>
        context.Response.StatusCode == StatusCodes.Status200OK && context.Response.Body.Length == 0;

    [Test]
    public async Task ARequestWhoseClientLeftBeforeItArrivedDoesNotRun()
    {
        using var limit = OnePlace();
        var ran = 0;
        Task CountAsync(HttpContext context)
        {
            ran++;
            return Task.CompletedTask;
        }

        var left = RequestOf(new CancellationToken(canceled: true));
        await limit.RunAsync(left, CountAsync).ConfigureAwait(false);
        var ranForTheClientThatLeft = ran;
        await limit.RunAsync(RequestOf(CancellationToken.None), CountAsync).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ranForTheClientThatLeft, Is.Zero);
            Assert.That(IsUnanswered(left), Is.True, "no refusal is written to a client that left");
            Assert.That(ran, Is.EqualTo(1), "the place is there for the next request");
        }
    }

    /// <summary>A place that comes back in the moment a waiting request's client leaves: the callback registered
    /// last on the client's token runs first, and ends the request that holds the place before the limit hears
    /// of the cancellation. The request that waited has the place and a client that left: it does not run, it is
    /// not refused, and the place goes to the next request.</summary>
    [Test]
    public async Task APlaceGivenAsTheClientLeavesIsNotUsedForIt()
    {
        using var limit = OnePlace();
        var holder = new TaskCompletionSource();
        var holding = limit.RunAsync(RequestOf(CancellationToken.None), _ => holder.Task);
        using var leaving = new CancellationTokenSource();
        var waiter = RequestOf(leaving.Token);
        var ranForTheClientThatLeft = 0;
        var waiting = limit.RunAsync(waiter, _ =>
        {
            ranForTheClientThatLeft++;
            return Task.CompletedTask;
        });
        Assert.That(limit.QueuedRequestCount, Is.EqualTo(1));

        await using var givingThePlaceBack = leaving.Token.Register(holder.SetResult).ConfigureAwait(false);
        await leaving.CancelAsync().ConfigureAwait(false);
        await holding.WaitAsync(Patience).ConfigureAwait(false);
        await waiting.WaitAsync(Patience).ConfigureAwait(false);
        var ranNext = 0;
        await limit.RunAsync(RequestOf(CancellationToken.None), _ =>
        {
            ranNext++;
            return Task.CompletedTask;
        }).WaitAsync(Patience).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ranForTheClientThatLeft, Is.Zero);
            Assert.That(IsUnanswered(waiter), Is.True);
            Assert.That(ranNext, Is.EqualTo(1));
            Assert.That(limit.QueuedRequestCount, Is.Zero);
        }
    }

    [Test]
    public async Task APlaceComesBackWhenAHandlerThrows()
    {
        for (var request = 0; request < Limit + 3; request++)
        {
            Assert.That(await StatusOfAsync(GetAsync("/api/probe/throw")).ConfigureAwait(false),
                Is.EqualTo(HttpStatusCode.InternalServerError));
        }

        await HoldAsync("first").ConfigureAwait(false);
        await HoldAsync("second").ConfigureAwait(false);
        Assert.That(Places.QueuedRequestCount, Is.Zero);
    }

    /// <summary>The gate comes first: with every place taken, a request without an accepted credential has its 401
    /// at once, and the sign-in, the sign-out and <c>/up</c>, which need none, are answered. None of them waits,
    /// so a client without a key does not lengthen the wait of one with a key.</summary>
    [Test]
    public async Task ARequestWithoutACredentialNeitherWaitsNorTakesAPlace()
    {
        await HoldAsync("first").ConfigureAwait(false);
        await HoldAsync("second").ConfigureAwait(false);

        async Task<HttpStatusCode> SendAsync(HttpMethod method, string path, string? apiKey = null, object? body = null)
        {
            using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
            if (apiKey is not null)
            {
                request.Headers.Add("X-Api-Key", apiKey);
            }

            if (method != HttpMethod.Get)
            {
                request.Headers.Add("Origin", TestHost.Origin);
            }

            request.Content = body is null ? null : JsonContent.Create(body);
            using var response = await _host.Anonymous.SendAsync(request).WaitAsync(Patience).ConfigureAwait(false);
            return response.StatusCode;
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await SendAsync(HttpMethod.Get, Held).ConfigureAwait(false), Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await SendAsync(HttpMethod.Get, Held, TestCredentials.NewKey()).ConfigureAwait(false),
                Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await SendAsync(HttpMethod.Post, "/api/session", body: new { apiKey = TestCredentials.ApiKey })
                .ConfigureAwait(false), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await SendAsync(HttpMethod.Delete, "/api/session").ConfigureAwait(false), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await SendAsync(HttpMethod.Get, "/up").ConfigureAwait(false), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Places.QueuedRequestCount, Is.Zero);
            Assert.That(_probe.Entered, Is.EqualTo(new[] { "first", "second" }));
        }
    }

    /// <summary>Every request the gate lets through under a credential takes a place, whatever it matched: an
    /// endpoint added later is counted without a mark of its own.</summary>
    [Test]
    public async Task ARouteNoEndpointMatchesWaitsUnderACredentialToo()
    {
        var first = await HoldAsync("first").ConfigureAwait(false);
        await HoldAsync("second").ConfigureAwait(false);
        var unknown = await SendAndWaitForQueueAsync("/api/no-such-route", waiting: 1).ConfigureAwait(false);

        first.Release.SetResult();
        Assert.That(await StatusOfAsync(unknown).ConfigureAwait(false), Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task ASessionTakesAPlaceAsAKeyDoes()
    {
        using var signIn = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/session", UriKind.Relative))
        {
            Content = JsonContent.Create(new { apiKey = TestCredentials.ApiKey }),
        };
        signIn.Headers.Add("Origin", TestHost.Origin);
        using var signedIn = await _host.Anonymous.SendAsync(signIn).ConfigureAwait(false);
        var cookie = signedIn.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        await HoldAsync("first").ConfigureAwait(false);
        await HoldAsync("second").ConfigureAwait(false);

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Held + "?name=session", UriKind.Relative));
        request.Headers.Add("Cookie", cookie);
        var pending = _host.Anonymous.SendAsync(request);
        await WaitUntilAsync(() => Places.QueuedRequestCount == 1).ConfigureAwait(false);
        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.That(await StatusOfAsync(pending).ConfigureAwait(false), Is.EqualTo(HttpStatusCode.ServiceUnavailable));
    }

    /// <summary>The gate runs first, so a request that waits has spent one request of its key's budget: at
    /// a budget of 10, two requests with a place and eight that wait leave none, and the next is the gate's 429,
    /// which does not wait.</summary>
    [Test]
    public async Task ARequestThatWaitsHasSpentItsKeysBudget()
    {
        var probe = new HeldProbe();
        await using var host = await TestHost.StartAsync("Production", probe.Map, builder =>
        {
            builder.Configuration["Concurrency:MaxRequests"] = "2";
            builder.Configuration["Quota:RequestsPerMinute"] = "10";
            builder.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(Start));
        }).ConfigureAwait(false);
        var limit = host.Server.Services.GetRequiredService<ConcurrencyLimit>();
        var pending = new List<Task<HttpResponseMessage>>();
        try
        {
            for (var request = 1; request <= 10; request++)
            {
                pending.Add(host.Client.GetAsync(new Uri(Held + "?name=" + request, UriKind.Relative)));
                var waiting = Math.Max(0, request - 2);
                await WaitUntilAsync(() => probe.Entered.Count == Math.Min(request, 2) && limit.QueuedRequestCount == waiting)
                    .ConfigureAwait(false);
            }

            using var past = await host.Client.GetAsync(new Uri(Held + "?name=past", UriKind.Relative))
                .WaitAsync(Patience).ConfigureAwait(false);
            var text = await past.Content.ReadAsStringAsync().ConfigureAwait(false);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(past.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests), text);
                Assert.That(text, Does.Contain("\"errorCode\":\"QuotaExceeded\""));
                Assert.That(limit.QueuedRequestCount, Is.EqualTo(8));
            }
        }
        finally
        {
            probe.ReleaseAll();
        }
    }

    /// <summary>The gate renews a session's cookie before the request waits, so the refusal carries the
    /// renewal: the request was the session's, whatever the service then had room for.</summary>
    [Test]
    public async Task ARefusedRequestOfASessionKeepsItsRenewal()
    {
        using var signIn = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/session", UriKind.Relative))
        {
            Content = JsonContent.Create(new { apiKey = TestCredentials.ApiKey }),
        };
        signIn.Headers.Add("Origin", TestHost.Origin);
        using var signedIn = await _host.Anonymous.SendAsync(signIn).ConfigureAwait(false);
        var cookie = signedIn.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        // Past half of the idle timeout of 30 days, where the gate renews.
        _time.Advance(TimeSpan.FromDays(16));
        await HoldAsync("first").ConfigureAwait(false);
        await HoldAsync("second").ConfigureAwait(false);

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Held + "?name=session", UriKind.Relative));
        request.Headers.Add("Cookie", cookie);
        var pending = _host.Anonymous.SendAsync(request);
        await WaitUntilAsync(() => Places.QueuedRequestCount == 1).ConfigureAwait(false);
        _time.Advance(TimeSpan.FromSeconds(10));
        using var refused = await pending.WaitAsync(Patience).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(refused.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies.Single() : null,
                Does.StartWith("__Host-atr-session=").And.Not.StartWith(cookie + ";"));
        }
    }

    /// <summary>Refusals write one line a minute, not one for each: their number is the clients' to choose. The
    /// line names the count and its setting, and no request.</summary>
    [Test]
    public async Task RefusalsAreLoggedOnceAMinute()
    {
        await HoldAsync("first").ConfigureAwait(false);
        await HoldAsync("second").ConfigureAwait(false);

        async Task RefuseAsync(int requests)
        {
            var pending = new List<Task<HttpResponseMessage>>();
            for (var request = 1; request <= requests; request++)
            {
                pending.Add(await SendAndWaitForQueueAsync(Held + "?name=unheard", waiting: request).ConfigureAwait(false));
            }

            _time.Advance(TimeSpan.FromSeconds(10));
            foreach (var response in pending)
            {
                Assert.That(await StatusOfAsync(response).ConfigureAwait(false), Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            }
        }

        await RefuseAsync(3).ConfigureAwait(false);
        var afterTheFirst = BusyLines();
        _time.Advance(TimeSpan.FromSeconds(50) - TimeSpan.FromTicks(1));
        await RefuseAsync(2).ConfigureAwait(false);
        var insideTheMinute = BusyLines().Count;
        await RefuseAsync(1).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterTheFirst, Has.Count.EqualTo(1));
            Assert.That(afterTheFirst[0], Does.Contain("Concurrency:MaxRequests").And.Contain("waited 10 seconds"));
            Assert.That(insideTheMinute, Is.EqualTo(1), "one tick short of a minute after the line");
            Assert.That(BusyLines(), Has.Count.EqualTo(2), "more than a minute after the line");
            Assert.That(_log.Lines.Select(line => line.Level), Is.All.EqualTo(LogLevel.Warning));
            Assert.That(_log.Lines.Select(line => line.Text), Has.None.Contains("probe").And.None.Contains("unheard"));
        }
    }

    [Test]
    public void TheShippedCountIsFour() =>
        Assert.That(new ConcurrencyLimitOptions().MaxRequests, Is.EqualTo(4));

    /// <summary>The count is at least one request and at most the listener's connections.</summary>
    [TestCase("1", true)]
    [TestCase("100", true)]
    [TestCase("0", false)]
    [TestCase("101", false)]
    [TestCase("many", false)]
    public async Task TheHostStartsWithACountInsideItsRangeAlone(string value, bool starts)
    {
        await using var app = TestHost.Build("Production",
            configure: builder => builder.Configuration["Concurrency:MaxRequests"] = value);
        if (starts)
        {
            await app.StartAsync().ConfigureAwait(false);
            await app.StopAsync().ConfigureAwait(false);
        }
        else
        {
            Assert.That(async () => await app.StartAsync().ConfigureAwait(false),
                Throws.InstanceOf<Exception>().With.Message.Contains("MaxRequests"));
        }
    }

    /// <summary>
    /// The place is kept while the answer is sent, over Kestrel and a client that does not read: the handler has
    /// returned and its 16 MiB answer does not fit the buffers between the two, so the write to the connection
    /// waits, and the next request waits for the place. Once the client reads, the place comes back.
    /// </summary>
    [Test]
    public async Task APlaceIsKeptUntilTheAnswerIsWrittenToTheConnection()
    {
        var handlerReturned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var listener = await TlsTests.StartAsync(
            mapEndpoints: app => app.MapGet("/api/probe/large", Ok<GetProbeResponseDTO> () =>
            {
                handlerReturned.TrySetResult();
                return TypedResults.Ok(HeldProbe.Answer(new string('a', 16 * 1024 * 1024)));
            }).ProducesEnvelope<GetProbeResponseDTO>().WithName("GetProbeLarge"),
            configure: builder => builder.Configuration["Concurrency:MaxRequests"] = "1").ConfigureAwait(false);
        var limit = listener.App.Services.GetRequiredService<ConcurrencyLimit>();
        // A small receive buffer, set before the connection is made, keeps the kernel from taking the answer in.
        using var slow = TlsTests.ClientFor(listener.Ports[0], socket => socket.ReceiveBufferSize = 4096);
        using var other = TlsTests.ClientFor(listener.Ports[0]);
        slow.DefaultRequestHeaders.Add("X-Api-Key", TestCredentials.ApiKey);
        other.DefaultRequestHeaders.Add("X-Api-Key", TestCredentials.ApiKey);

        using var large = await slow.GetAsync(new Uri("api/probe/large", UriKind.Relative),
            HttpCompletionOption.ResponseHeadersRead).WaitAsync(Patience).ConfigureAwait(false);
        await handlerReturned.Task.WaitAsync(Patience).ConfigureAwait(false);
        var next = other.GetAsync(new Uri("api/reports", UriKind.Relative));
        await WaitUntilAsync(() => limit.QueuedRequestCount == 1).ConfigureAwait(false);
        Assert.That(next.IsCompleted, Is.False, "the answer before it is still being sent");

        var body = await large.Content.ReadAsByteArrayAsync().WaitAsync(Patience).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(body, Has.Length.GreaterThan(16 * 1024 * 1024));
            Assert.That(await StatusOfAsync(next).ConfigureAwait(false), Is.EqualTo(HttpStatusCode.OK));
        }
    }

    /// <summary>
    /// An answer has its length at the listener's minimum rate to be taken, by the clock the test moves: one tick
    /// before that the client that does not read still holds the place, and at it the connection is closed, the
    /// place goes to the request that waited, and the log has one line without the request's path.
    /// </summary>
    [Test]
    public async Task AnAnswerThatIsNotTakenInItsTimeClosesTheConnectionAndGivesThePlaceBack()
    {
        var time = new FakeTimeProvider(TimeProvider.System.GetUtcNow());
        var log = new CapturingLogger<WholeEnvelopeResult>();
        await using var listener = await TlsTests.StartAsync(
            mapEndpoints: app => app.MapGet("/api/probe/large/{name}", Ok<GetProbeResponseDTO> (string name) =>
                    TypedResults.Ok(HeldProbe.Answer(new string('a', 16 * 1024 * 1024))))
                .ProducesEnvelope<GetProbeResponseDTO>().WithName("GetProbeLarge"),
            configure: builder =>
            {
                builder.Configuration["Concurrency:MaxRequests"] = "1";
                builder.Services.AddSingleton<TimeProvider>(time);
                builder.Services.AddSingleton<ILogger<WholeEnvelopeResult>>(log);
            }).ConfigureAwait(false);
        var limit = listener.App.Services.GetRequiredService<ConcurrencyLimit>();
        using var stalled = TlsTests.ClientFor(listener.Ports[0], socket => socket.ReceiveBufferSize = 4096);
        using var other = TlsTests.ClientFor(listener.Ports[0]);
        stalled.DefaultRequestHeaders.Add("X-Api-Key", TestCredentials.ApiKey);
        other.DefaultRequestHeaders.Add("X-Api-Key", TestCredentials.ApiKey);

        // The headers leave with the first bytes of the body, so the answer's time has begun when they arrive.
        using var large = await stalled.GetAsync(new Uri("api/probe/large/secret-name", UriKind.Relative),
            HttpCompletionOption.ResponseHeadersRead).WaitAsync(Patience).ConfigureAwait(false);
        var length = large.Content.Headers.ContentLength!.Value;
        var allowed = Listen.GetResponseSendTimeout(length);
        time.Advance(allowed - TimeSpan.FromTicks(1));
        var next = other.GetAsync(new Uri("api/reports", UriKind.Relative));
        await WaitUntilAsync(() => limit.QueuedRequestCount == 1).ConfigureAwait(false);
        Assert.That(next.IsCompleted, Is.False, "one tick before the answer's time ends");

        time.Advance(TimeSpan.FromTicks(1));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(allowed, Is.EqualTo(TimeSpan.FromSeconds(length / 32768.0)).And.GreaterThan(TimeSpan.FromMinutes(8)));
            Assert.That(await StatusOfAsync(next).ConfigureAwait(false), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(async () => await large.Content.ReadAsByteArrayAsync().WaitAsync(Patience).ConfigureAwait(false),
                Throws.InstanceOf<HttpRequestException>().Or.InstanceOf<IOException>());
            Assert.That(log.Lines, Has.Count.EqualTo(1));
            Assert.That(log.Lines[0].Text, Is.EqualTo("GET /api/probe/large/{name}: the client did not take an answer "
                + $"of {length} bytes within 512 seconds, and its connection is closed"));
        }
    }

    /// <summary>An endpoint whose handler waits until the test lets it answer, and one that throws.</summary>
    private sealed class HeldProbe
    {
        private readonly ConcurrentQueue<string> _entered = new();
        private readonly ConcurrentQueue<TaskCompletionSource> _releases = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<TaskCompletionSource>> _handlers = new();

        /// <summary>The names of the requests whose handler ran, in that order.</summary>
        public IReadOnlyList<string> Entered => [.. _entered];

        /// <summary>An answer of the probe's envelope, as long as <paramref name="text"/> makes it.</summary>
        public static GetProbeResponseDTO Answer(string? text = null) => new()
        {
            Result = new GetProbeResponse
            {
                Summary = new AtrReportSummary
                {
                    Name = "post-upgrade",
                    Kind = AtrReportKind.Records,
                    Verdict = AtrReportVerdict.NotCollected,
                    Stale = false,
                    AtrVersion = text,
                },
            },
        };

        public void Map(WebApplication app)
        {
            app.MapGet(Held, async Task<Ok<GetProbeResponseDTO>> (string name, CancellationToken cancellationToken) =>
            {
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _entered.Enqueue(name);
                _releases.Enqueue(release);
                Handler(name).SetResult(release);
                await release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                return TypedResults.Ok(Answer());
            }).ProducesEnvelope<GetProbeResponseDTO>().WithName("GetProbeHeld");
            app.MapGet("/api/probe/throw", IResult () => throw new InvalidOperationException("a bug"))
                .ProducesEnvelope<GetProbeResponseDTO>().WithName("GetProbeThrow");
        }

        /// <summary>Completes when the handler of the request named <paramref name="name"/> runs, with what
        /// lets it answer.</summary>
        public Task<TaskCompletionSource> EnteredAsync(string name) => Handler(name).Task;

        public void ReleaseAll()
        {
            foreach (var release in _releases)
            {
                release.TrySetResult();
            }
        }

        private TaskCompletionSource<TaskCompletionSource> Handler(string name) => _handlers.GetOrAdd(name,
            _ => new TaskCompletionSource<TaskCompletionSource>(TaskCreationOptions.RunContinuationsAsynchronously));
    }
}
