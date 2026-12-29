using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ATR.Web.Platform.Access;
using ATR.Web.Platform.Errors;
using ATR.Web.PlatformModel.Types;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace ATR.Web.Tests;

/// <summary>
/// The event the log has for a request: its level and its text by the answer, the requests that have none because
/// another line reports them at a bounded rate, and the bound on the requests without an accepted credential. The
/// loggers here take every level, so a request without an event has none at any level.
/// </summary>
[TestFixture]
public sealed partial class RequestLogTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);
    private static readonly IPAddress Client = IPAddress.Parse("203.0.113.7");

    private FakeTimeProvider _time = null!;
    private CapturingLogger<RequestLog> _events = null!;
    private CapturingLogger<UnauthenticatedRequestLogLimiter> _limits = null!;
    private CapturingLogger<AccessGate> _gate = null!;

    [SetUp]
    public void Reset()
    {
        _time = new FakeTimeProvider(Start);
        _events = new CapturingLogger<RequestLog>();
        _limits = new CapturingLogger<UnauthenticatedRequestLogLimiter>();
        _gate = new CapturingLogger<AccessGate>();
    }

    private Task<TestHost> StartAsync() => TestHost.StartAsync("Production", Probe.Map, builder =>
    {
        builder.Configuration["Quota:RequestsPerMinute"] = "1000";
        builder.Services.AddSingleton<TimeProvider>(_time);
        builder.Services.AddSingleton<ILogger<RequestLog>>(_events);
        builder.Services.AddSingleton<ILogger<UnauthenticatedRequestLogLimiter>>(_limits);
        builder.Services.AddSingleton<ILogger<AccessGate>>(_gate);
    });

    /// <summary>One request from <see cref="Client"/>, with <paramref name="key"/> where there is one.</summary>
    private static async Task<(int StatusCode, string Body)> SendAsync(TestHost host, string method, string path,
        string? key = null, string? origin = null, string? body = null)
    {
        var context = await host.Server.SendAsync(http =>
        {
            http.Connection.RemoteIpAddress = Client;
            http.Request.Method = method;
            http.Request.Path = path;
            if (key is not null)
            {
                http.Request.Headers["X-Api-Key"] = key;
            }

            if (origin is not null)
            {
                http.Request.Headers.Origin = origin;
            }

            if (body is not null)
            {
                http.Request.ContentType = "application/json";
                http.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body));
                http.Request.ContentLength = body.Length;
                http.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody());
            }
        }).ConfigureAwait(false);
        using var reader = new StreamReader(context.Response.Body);
        return (context.Response.StatusCode, await reader.ReadToEndAsync().ConfigureAwait(false));
    }

    /// <summary>The test server says of a request built by hand that it has no body.</summary>
    private sealed class HasBody : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    /// <summary>Runs <paramref name="answer"/> as the pipeline inside the request log, and returns the events.</summary>
    private async Task<IReadOnlyList<(LogLevel Level, string Text)>> RunAsync(RequestDelegate answer,
        CancellationToken requestAborted = default)
    {
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IHostEnvironment>(new Microsoft.Extensions.Hosting.Internal.HostingEnvironment
            {
                EnvironmentName = "Production",
            })
            .AddOptions()
            .BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services, RequestAborted = requestAborted };
        context.Request.Method = "GET";
        context.Request.Path = "/api/overview";
        context.Connection.RemoteIpAddress = Client;
        context.Response.Body = new MemoryStream();
        await new RequestLog(new UnauthenticatedRequestLogLimiter(_time, _limits), _time, _events).RunAsync(context, answer)
            .ConfigureAwait(false);
        return _events.Lines;
    }

    [GeneratedRegex(@" in [0-9.]+ ms ")]
    private static partial Regex Elapsed();

    [TestCase("/api/probe/ok", 200, LogLevel.Information, "GET /api/probe/ok returned 200 in N ms to 203.0.113.7")]
    [TestCase("/api/probe/missing", 404, LogLevel.Warning, "GET /api/probe/missing returned 404 NotFound in N ms to 203.0.113.7, trace ")]
    [TestCase("/api/probe/validation", 400, LogLevel.Warning, "GET /api/probe/validation returned 400 InclusiveBetween in N ms to 203.0.113.7, trace ")]
    [TestCase("/api/probe/bind", 400, LogLevel.Warning, "GET /api/probe/bind returned 400 BadRequest in N ms to 203.0.113.7, trace ")]
    [TestCase("/api/unknown", 404, LogLevel.Warning, "GET /api/{**path} returned 404 NotFound in N ms to 203.0.113.7, trace ")]
    [TestCase("/api/probe/throw", 500, LogLevel.Error, "GET /api/probe/throw returned 500 InternalServerError in N ms to 203.0.113.7, trace ")]
    [TestCase("/api/probe/unavailable", 503, LogLevel.Error, "GET /api/probe/unavailable returned 503 SnapshotUnavailable in N ms to 203.0.113.7, trace ")]
    [TestCase("/up", 200, LogLevel.Debug, "GET /up returned 200 in N ms to 203.0.113.7")]
    [TestCase("/no-such-file.js", 404, LogLevel.Debug, "GET (no endpoint) returned 404 in N ms to 203.0.113.7")]
    public async Task ARequestHasOneEvent(string path, int status, LogLevel level, string text)
    {
        await using var host = await StartAsync().ConfigureAwait(false);
        var (statusCode, body) = await SendAsync(host, "GET", path, TestCredentials.ApiKey).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(statusCode, Is.EqualTo(status), body);
            Assert.That(_events.Lines, Has.Count.EqualTo(1));
            Assert.That(_events.Lines[0].Level, Is.EqualTo(level));
            var line = Elapsed().Replace(_events.Lines[0].Text, " in N ms ");
            if (text.EndsWith("trace ", StringComparison.Ordinal))
            {
                using var document = JsonDocument.Parse(body);
                text += document.RootElement.GetProperty("responseStatus").GetProperty("meta").GetProperty("traceId").GetString();
            }

            Assert.That(line, Is.EqualTo(text), "the trace is the one the client was told");
        }
    }

    [Test]
    public async Task ARequestWithoutACredentialIsAWarning()
    {
        await using var host = await StartAsync().ConfigureAwait(false);
        await SendAsync(host, "GET", "/api/overview").ConfigureAwait(false);
        Assert.That(_events.Lines.Single().Level, Is.EqualTo(LogLevel.Warning));
        Assert.That(_events.Lines.Single().Text, Does.StartWith("GET /api/overview returned 401 Unauthorized in "));
    }

    [Test]
    public async Task TheTimeIsThatOfTheWholeRequest()
    {
        var events = await RunAsync(_ =>
        {
            _time.Advance(TimeSpan.FromMilliseconds(1234.56));
            return Task.CompletedTask;
        }).ConfigureAwait(false);
        Assert.That(events.Single(), Is.EqualTo((LogLevel.Information,
            "GET (no endpoint) returned 200 in 1234.6 ms to 203.0.113.7")));
    }

    /// <summary>A refusal whose number is a client's to choose, or that a busy service gives, has a line of its own
    /// once a minute and no event.</summary>
    [Test]
    public async Task ARefusalWithALineOfItsOwnHasNoEvent()
    {
        foreach (var refusal in new[]
                 {
                     EnvelopeErrorResult.InvalidHost(), EnvelopeErrorResult.QuotaExceeded(TimeSpan.FromSeconds(1)),
                     EnvelopeErrorResult.ServiceBusy(TimeSpan.FromSeconds(1)),
                 })
        {
            Assert.That(await RunAsync(refusal.ExecuteAsync).ConfigureAwait(false), Is.Empty);
        }

        Assert.That(await RunAsync(EnvelopeErrorResult.TooManyRequests("x", TimeSpan.FromSeconds(1)).ExecuteAsync)
            .ConfigureAwait(false), Has.Count.EqualTo(1), "every other refusal has its event");
    }

    /// <summary>A client that leaves before an answer was written leaves the status at 200. The event says that the
    /// connection closed, and does not state that status.</summary>
    [Test]
    public async Task AClientThatLeftIsNotToldAsAnAnswer()
    {
        var events = await RunAsync(_ =>
        {
            _time.Advance(TimeSpan.FromMilliseconds(5));
            return Task.CompletedTask;
        }, new CancellationToken(canceled: true)).ConfigureAwait(false);
        Assert.That(events.Single(), Is.EqualTo((LogLevel.Information,
            "GET (no endpoint): the connection to 203.0.113.7 closed after 5 ms, before the request had ended")));
    }

    /// <summary>An exception that leaves the pipeline, as one thrown once the answer has begun does, goes on to the
    /// server, and the event is an Error.</summary>
    [Test]
    public void AnExceptionThatLeavesThePipelineIsAnErrorAndGoesOn()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(async () => await RunAsync(_ => throw new InvalidOperationException("late")).ConfigureAwait(false),
                Throws.InvalidOperationException.With.Message.EqualTo("late"));
            Assert.That(_events.Lines.Single().Level, Is.EqualTo(LogLevel.Error));
            Assert.That(_events.Lines.Single().Text, Does.Contain("the connection to 203.0.113.7 closed"));
        }
    }

    /// <summary>A client without a credential that sends requests as fast as it can has the events of the first ones of
    /// a minute, whatever it asks for. One Warning says that the others have none, and the next minute's counts them.
    /// The gate's lines for the same requests are bounded with them.</summary>
    [Test]
    public async Task AFloodWithoutACredentialHasABoundedNumberOfLines()
    {
        await using var host = await StartAsync().ConfigureAwait(false);
        async Task FloodAsync()
        {
            for (var request = 0; request < 50; request++)
            {
                await SendAsync(host, "GET", "/api/overview").ConfigureAwait(false);
                await SendAsync(host, "GET", "/up").ConfigureAwait(false);
                await SendAsync(host, "DELETE", "/api/session", origin: "https://attacker.example").ConfigureAwait(false);
                await SendAsync(host, "GET", "/api/" + request).ConfigureAwait(false);
            }
        }

        await FloodAsync().ConfigureAwait(false);
        var (events, gate) = (_events.Lines.Count, _gate.Lines.Count);
        _time.Advance(TimeSpan.FromMinutes(1) - TimeSpan.FromTicks(1));
        await FloodAsync().ConfigureAwait(false);
        var insideTheMinute = _events.Lines.Count;
        _time.Advance(TimeSpan.FromTicks(1));
        await FloodAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(events, Is.EqualTo(60));
            Assert.That(gate, Is.EqualTo(15), "the refused origins among the 60");
            Assert.That(insideTheMinute, Is.EqualTo(60));
            Assert.That(_events.Lines, Has.Count.EqualTo(120));
            Assert.That(_limits.Lines.Select(line => line.Level), Is.EqualTo(new[] { LogLevel.Warning, LogLevel.Warning }));
            Assert.That(_limits.Lines[0].Text, Does.StartWith("60 requests without an accepted credential").And.Contain("; 0 had none"));
            Assert.That(_limits.Lines[1].Text, Does.Contain("; 340 had none"), "140 of the first flood and the 200 of the second");
        }
    }

    /// <summary>A server error tells of a fault of the service. A flood of refusals does not hide the one of a request
    /// without a credential: it has the event with the exception, and the trace id the client was told. A client that
    /// repeats such a request is limited too, and a request with a key still has its event.</summary>
    [Test]
    public async Task AFloodDoesNotHideAServerError()
    {
        await using var host = await StartAsync().ConfigureAwait(false);
        for (var request = 0; request < 100; request++)
        {
            await SendAsync(host, "GET", "/api/overview").ConfigureAwait(false);
        }

        async Task<int> ErrorsAfterAsync(int requests, string path, string? key = null)
        {
            for (var request = 0; request < requests; request++)
            {
                var (statusCode, _) = await SendAsync(host, "GET", path, key).ConfigureAwait(false);
                Assert.That(statusCode, Is.EqualTo(500));
            }

            return _events.Lines.Count(line => line.Level == LogLevel.Error);
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await ErrorsAfterAsync(1, "/probe/throw").ConfigureAwait(false), Is.EqualTo(1));
            Assert.That(await ErrorsAfterAsync(99, "/probe/throw").ConfigureAwait(false), Is.EqualTo(60));
            Assert.That(await ErrorsAfterAsync(1, "/api/probe/throw", TestCredentials.ApiKey).ConfigureAwait(false), Is.EqualTo(61));
            Assert.That(_events.Lines.Count(line => line.Level == LogLevel.Warning), Is.EqualTo(60), "the refusals");
            Assert.That(_limits.Lines.Select(line => line.Text[..18]), Is.EqualTo(new[] { "60 requests withou", "60 server errors o" }));
        }
    }

    /// <summary>Server errors do not take from what the other requests may write.</summary>
    [Test]
    public async Task ServerErrorsLeaveTheOtherRequestsTheirLines()
    {
        await using var host = await StartAsync().ConfigureAwait(false);
        for (var request = 0; request < 100; request++)
        {
            await SendAsync(host, "GET", "/probe/throw").ConfigureAwait(false);
        }

        await SendAsync(host, "GET", "/api/overview").ConfigureAwait(false);
        Assert.That(_events.Lines.Count(line => line.Level == LogLevel.Warning), Is.EqualTo(1));
    }

    /// <summary>The sign-out answers without a credential and does not read its cookie, so it is limited as a request
    /// without one, whatever session the browser had.</summary>
    [Test]
    public async Task ASignOutIsLimitedAsARequestWithoutACredential()
    {
        await using var host = await StartAsync().ConfigureAwait(false);
        for (var request = 0; request < 100; request++)
        {
            await SendAsync(host, "DELETE", "/api/session", origin: TestHost.Origin).ConfigureAwait(false);
        }

        Assert.That(_events.Lines.Select(line => Elapsed().Replace(line.Text, " in N ms ")),
            Is.EqualTo(Enumerable.Repeat("DELETE /api/session returned 200 in N ms to 203.0.113.7", 60)));
    }

    /// <summary>What the log is read for keeps its event during such a flood: a request with an accepted key,
    /// a refused key and a sign-in, each with the client's address.</summary>
    [Test]
    public async Task AFloodDoesNotHideTheRequestsWithAKey()
    {
        await using var host = await StartAsync().ConfigureAwait(false);
        for (var request = 0; request < 100; request++)
        {
            await SendAsync(host, "GET", "/api/overview").ConfigureAwait(false);
        }

        var flood = _events.Lines.Count;
        var refused = TestCredentials.ApiKey[..^1] + (TestCredentials.ApiKey[^1] == 'A' ? 'B' : 'A');
        await SendAsync(host, "GET", "/api/overview", TestCredentials.ApiKey).ConfigureAwait(false);
        await SendAsync(host, "GET", "/api/overview", refused).ConfigureAwait(false);
        await SendAsync(host, "POST", "/api/session", origin: TestHost.Origin,
            body: JsonSerializer.Serialize(new { apiKey = TestCredentials.ApiKey })).ConfigureAwait(false);
        var kept = _events.Lines.Skip(flood).Select(line => Elapsed().Replace(line.Text, " in N ms ")).ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(flood, Is.EqualTo(60));
            Assert.That(kept, Has.Count.EqualTo(3));
            Assert.That(kept[0], Is.EqualTo("GET /api/overview returned 200 in N ms to 203.0.113.7"));
            Assert.That(kept[1], Does.StartWith("GET /api/overview returned 401 Unauthorized in N ms to 203.0.113.7"));
            Assert.That(kept[2], Is.EqualTo("POST /api/session returned 200 in N ms to 203.0.113.7"));
        }
    }

    /// <summary>A session is an accepted credential too, and one that is refused is not.</summary>
    [Test]
    public async Task ASessionKeepsItsEventsAndARefusedOneDoesNot()
    {
        await using var host = await StartAsync().ConfigureAwait(false);
        using var signIn = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/session", UriKind.Relative))
        {
            Content = new StringContent(JsonSerializer.Serialize(new { apiKey = TestCredentials.ApiKey }),
                System.Text.Encoding.UTF8, "application/json"),
        };
        signIn.Headers.Add("Origin", TestHost.Origin);
        using var signedIn = await host.Anonymous.SendAsync(signIn).ConfigureAwait(false);
        var cookie = signedIn.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        async Task ReadAsync(string value)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/overview", UriKind.Relative));
            request.Headers.Add("Cookie", value);
            using var response = await host.Anonymous.SendAsync(request).ConfigureAwait(false);
        }

        for (var request = 0; request < 100; request++)
        {
            await ReadAsync(cookie + "x").ConfigureAwait(false);
        }

        var refused = _events.Lines.Count(line => line.Text.Contains(" 401 ", StringComparison.Ordinal));
        for (var request = 0; request < 100; request++)
        {
            await ReadAsync(cookie).ConfigureAwait(false);
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(refused, Is.EqualTo(60));
            Assert.That(_gate.Lines.Count(line => line.Text.StartsWith("Session refused", StringComparison.Ordinal)), Is.EqualTo(60));
            Assert.That(_events.Lines.Count(line => line.Text.StartsWith("GET /api/overview returned 200", StringComparison.Ordinal)),
                Is.EqualTo(100));
        }
    }

    /// <summary>A sign-in under another of the service's names is refused before its key is looked at, so its line of
    /// the gate is bounded as the event is.</summary>
    [Test]
    public async Task TheLineOfASignInUnderAnotherNameIsBoundedToo()
    {
        await using var host = await StartAsync().ConfigureAwait(false);
        var gate = host.Server.Services.GetRequiredService<AccessGate>();
        var lines = new UnauthenticatedRequestLogLimiter(_time, _limits);
        for (var request = 0; request < 100; request++)
        {
            var context = new DefaultHttpContext();
            context.Request.Host = new HostString("localhost");
            context.Features.Set(new RequestOutcome(lines));
            gate.RefuseOtherHost(context.Request);
        }

        Assert.That(_gate.Lines, Has.Count.EqualTo(60));
    }
}
