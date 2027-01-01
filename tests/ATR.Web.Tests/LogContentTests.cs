using System.Net;
using ATR.Web.Platform.Access;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Serilog.Events;

namespace ATR.Web.Tests;

/// <summary>
/// What the service's log holds as its own logging configuration writes it, at Verbose for every category, the
/// lowest an operator can set through <c>Serilog:MinimumLevel:Default</c> and
/// <c>Serilog:MinimumLevel:Override:Microsoft.AspNetCore</c> to look into a problem: the events, their properties and
/// those of the request's scope, as the journal receives them. A request's path, query, method and headers are the
/// client's text; the framework's events below Warning, which write the URL, are dropped in the code, and the
/// service's own lines take the rest through <see cref="LogText"/>, so a credential sent in one of them does not
/// reach the journal. A refusal a client repeats at will writes a bounded number of lines at any level.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class LogContentTests
{
    private const string OtherHost = "attacker.example";
    private static readonly DateTimeOffset Start = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly string Key = TestCredentials.ApiKey;
    private static readonly string Secret = TestCredentials.ApiKey[13..];

    private FakeTimeProvider _time = null!;
    private TestHost _host = null!;

    [SetUp]
    public async Task StartAsync()
    {
        _time = new FakeTimeProvider(Start);
        _host = await TestHost.StartAsync("Production", configure: builder =>
        {
            RecordingSink.Configure(builder.Configuration, "Verbose");
            builder.Configuration["Quota:RequestsPerMinute"] = "10";
            builder.Services.AddSingleton<TimeProvider>(_time);
        }).ConfigureAwait(false);
        RecordingSink.Instance.Clear();
    }

    [TearDown]
    public async Task StopAsync()
    {
        await _host.DisposeAsync().ConfigureAwait(false);
        RecordingSink.Instance.Clear();
    }

    private async Task<HttpStatusCode> SendAsync(HttpMethod method, string path, string? host = null,
        string? origin = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (host is not null)
        {
            request.Headers.Host = host;
        }

        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        using var response = await _host.Client.SendAsync(request).ConfigureAwait(false);
        return response.StatusCode;
    }

    /// <summary>The fields of a request that <see cref="HttpClient"/> would not send as they are.</summary>
    private async Task<int> SendRawAsync(string method, string path, string host)
    {
        var context = await _host.Server.SendAsync(http =>
        {
            http.Request.Method = method;
            http.Request.Path = path;
            http.Request.Headers.Host = host;
            http.Request.Headers["X-Api-Key"] = Key;
        }).ConfigureAwait(false);
        return context.Response.StatusCode;
    }

    private static IReadOnlyList<string> From(string category) =>
        [.. RecordingSink.Instance.Events
            .Where(logEvent => logEvent.Properties.TryGetValue("SourceContext", out var value)
                && value is ScalarValue { Value: string name } && name == category)
            .Select(logEvent => logEvent.RenderMessage(System.Globalization.CultureInfo.InvariantCulture))];

    private static List<LogEvent> FrameworkDetail() =>
        [.. RecordingSink.Instance.Events.Where(logEvent => logEvent.Level < LogEventLevel.Warning
            && logEvent.Properties.TryGetValue("SourceContext", out var value)
            && value is ScalarValue { Value: string name }
            && name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal))];

    /// <summary>An API key sent as a path segment, in a query, as a method, a <c>Host</c> or an <c>Origin</c> is
    /// refused, not found or ignored, and each refusal writes its line; none of the lines, their properties included,
    /// holds the key, and no event of the framework below Warning is written. The lines name the route and mark the
    /// client's text they leave out.</summary>
    [Test]
    public async Task AKeyInAPathAMethodOrAHeaderIsNotLogged()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await SendAsync(HttpMethod.Get, "/" + Key, OtherHost).ConfigureAwait(false),
                Is.EqualTo(HttpStatusCode.BadRequest));
            _time.Advance(HostCheck.LogInterval);
            Assert.That(await SendRawAsync("GET", "/up", Key).ConfigureAwait(false), Is.EqualTo(400));
            _time.Advance(HostCheck.LogInterval);
            Assert.That(await SendRawAsync(Key, "/" + Key, OtherHost).ConfigureAwait(false), Is.EqualTo(400));
            Assert.That(await SendAsync(HttpMethod.Get, "/api/reports/" + Key).ConfigureAwait(false),
                Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(await SendAsync(HttpMethod.Get, "/api/" + Key).ConfigureAwait(false),
                Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(await SendAsync(HttpMethod.Delete, "/api/session", origin: "https://" + Key).ConfigureAwait(false),
                Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(await SendRawAsync(Key, "/api/session", "atr-eye.localhost").ConfigureAwait(false),
                Is.Not.EqualTo(200));
            Assert.That(await SendAsync(HttpMethod.Get, "/api/overview?key=" + Key).ConfigureAwait(false),
                Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await SendAsync(HttpMethod.Get, "/up?key=" + Key).ConfigureAwait(false),
                Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await SendAsync(HttpMethod.Get, "/reports/" + Key).ConfigureAwait(false),
                Is.Not.EqualTo(HttpStatusCode.OK));
        }

        var texts = RecordingSink.Instance.Texts;
        var hostLines = From(typeof(HostCheck).FullName!);
        var requestLines = From(typeof(RequestLog).FullName!);
        var gateLines = From(typeof(AccessGate).FullName!);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(texts, Has.None.Contains(Secret), string.Join("\n", texts));
            Assert.That(FrameworkDetail(), Is.Empty);
            Assert.That(hostLines, Has.Count.EqualTo(3));
            Assert.That(hostLines[0], Does.Contain("A \"GET\" request from \"(no address)\" was refused: its Host is \"attacker.example\""));
            Assert.That(hostLines[1], Does.Contain("its Host is \"(not a host name)\""));
            Assert.That(hostLines[2], Does.Contain("A \"(another method)\" request from"));
            Assert.That(requestLines, Has.Some.Contains("\"GET\" \"/api/reports/{report}\" returned 404 \"NotFound\""));
            Assert.That(requestLines, Has.Some.Contains("\"GET\" \"/api/{**path}\" returned 404 \"NotFound\""));
            Assert.That(gateLines, Has.Some.Contains("\"DELETE\" \"/api/session\" refused: its Origin is \"(not an origin)\""));
        }
    }

    /// <summary>At Verbose, a client that sends requests under another name, or past its key's budget, as fast as it
    /// can writes the bounded lines of the host check and of the gate, and neither refusal has an event of its request:
    /// the number of lines does not follow the number of requests.</summary>
    [Test]
    public async Task ABurstOfRefusalsWritesBoundedLinesAtAnyLevel()
    {
        for (var request = 0; request < 200; request++)
        {
            Assert.That(await SendAsync(HttpMethod.Get, "/api/overview", OtherHost).ConfigureAwait(false),
                Is.EqualTo(HttpStatusCode.BadRequest));
        }

        var answered = 0;
        for (var request = 0; request < 200; request++)
        {
            answered += await SendAsync(HttpMethod.Get, "/api/overview").ConfigureAwait(false) == HttpStatusCode.OK
                ? 1
                : 0;
        }

        var texts = RecordingSink.Instance.Texts;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(answered, Is.EqualTo(10), "the budget of 10 a minute is spent, and 190 are refused");
            Assert.That(From(typeof(HostCheck).FullName!), Has.Count.EqualTo(1));
            Assert.That(From(typeof(AccessGate).FullName!), Has.Exactly(1).Contains("past its budget"));
            Assert.That(From(typeof(RequestLog).FullName!), Has.Count.EqualTo(10), "the requests the budget holds");
            Assert.That(FrameworkDetail(), Is.Empty);
            Assert.That(texts, Has.Count.LessThan(20), string.Join("\n", texts));
        }
    }
}
