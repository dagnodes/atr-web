using System.Net;
using System.Text.Json;
using ATR.WebUI.ServiceInterface.Access;
using ATR.WebUI.ServiceInterface.Errors;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace ATR.WebUI.Tests;

/// <summary>
/// The check of a request's <c>Host</c> against <c>AllowedHosts</c>, which the shipped appsettings.json sets to
/// <c>atr.localhost</c> alone, the name of the certificate and of the session. The check is the application's own
/// middleware, so its refusal is the envelope with the security headers on every path; the framework's host filter,
/// which answers ahead of the pipeline with a page of its own, is not registered.
/// </summary>
[TestFixture]
public sealed class HostCheckTests
{
    private const string IndexMarker = "<!-- spa index -->";

    private string _webRoot = null!;
    private TestHost _host = null!;

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        _webRoot = Directory.CreateTempSubdirectory("atr-webui-wwwroot-").FullName;
        await File.WriteAllTextAsync(Path.Combine(_webRoot, "index.html"), IndexMarker).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(_webRoot, "main.js"), "// bundle").ConfigureAwait(false);
        _host = await TestHost.StartAsync("Production", Probe.Map, webRoot: _webRoot).ConfigureAwait(false);
    }

    [OneTimeTearDown]
    public async Task StopAsync()
    {
        await _host.DisposeAsync().ConfigureAwait(false);
        Directory.Delete(_webRoot, recursive: true);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string host, bool withKey = true)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Host = host;
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Origin", "https://" + host);
        }

        return await (withKey ? _host.Client : _host.Anonymous).SendAsync(request).ConfigureAwait(false);
    }

    /// <summary>The refusal as a client sees it: the envelope without a result, the headers of every response, and
    /// nothing kept by a cache. It does not list the names the service answers under.</summary>
    private static void AssertRefused(HttpStatusCode status, string? contentType, string? cacheControl,
        Func<string, IEnumerable<string>?> header, string text)
    {
        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), text);
        Assert.That(contentType, Does.StartWith("application/json"));
        using var document = JsonDocument.Parse(text);
        Assert.That(document.RootElement.EnumerateObject().Select(property => property.Name),
            Is.EqualTo(new[] { "responseStatus" }));
        var responseStatus = document.RootElement.GetProperty("responseStatus");
        Assert.That(responseStatus.GetProperty("errorCode").GetString(), Is.EqualTo("InvalidHost"));
        Assert.That(responseStatus.GetProperty("meta").GetProperty("traceId").GetString(), Is.Not.Empty);
        Assert.That(text, Does.Not.Contain("atr.localhost").And.Not.Contain("Invalid Hostname"));
        Assert.That(cacheControl, Is.EqualTo("no-store"), "on a path under /api and on any other");
        Assert.That(header("X-Content-Type-Options"), Is.EqualTo(new[] { "nosniff" }));
        Assert.That(header("X-Frame-Options"), Is.EqualTo(new[] { "DENY" }));
        Assert.That(header("Content-Security-Policy")?.Single(), Does.StartWith("default-src 'self';"));
        Assert.That(header("Strict-Transport-Security"), Is.EqualTo(new[] { "max-age=31536000" }));
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        AssertRefused(response.StatusCode, response.Content.Headers.ContentType?.ToString(),
            response.Headers.CacheControl?.ToString(),
            name => response.Headers.TryGetValues(name, out var values) ? values : null, text);
    }

    [TestCase("atr.localhost:28626")]
    [TestCase("atr.localhost")]
    [TestCase("ATR.localhost")]
    [TestCase("Atr.LocalHost:443")]
    public async Task TheServicesNameIsServedWithAnyPortAndInAnyLetterCase(string host)
    {
        using var up = await SendAsync(HttpMethod.Get, "/up", host).ConfigureAwait(false);
        using var overview = await SendAsync(HttpMethod.Get, "/api/overview", host).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(up.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await up.Content.ReadAsStringAsync().ConfigureAwait(false), Is.EqualTo("up"));
            Assert.That(overview.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }
    }

    /// <summary>The loopback names and addresses, the development name, a name that only begins or ends like the
    /// service's, and the service's name with a trailing dot are all another name.</summary>
    [TestCase("localhost:28626")]
    [TestCase("127.0.0.1:28626")]
    [TestCase("[::1]:28626")]
    [TestCase("atr-dev.localhost:38610")]
    [TestCase("atr.localhost.example:28626")]
    [TestCase("x.atr.localhost")]
    [TestCase("xatr.localhost")]
    [TestCase("atr.localhost.:28626")]
    [TestCase("attacker.example:8080")]
    public async Task AnotherNameIsRefusedOnEveryKindOfPath(string host)
    {
        using (Assert.EnterMultipleScope())
        {
            foreach (var path in new[] { "/up", "/", "/main.js", "/report/layout", "/api/overview", "/api/x", "/API/reports" })
            {
                using var response = await SendAsync(HttpMethod.Get, path, host).ConfigureAwait(false);
                await AssertRefusedAsync(response).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The check answers ahead of routing and of the access gate: under another name no endpoint runs, a
    /// request without a credential is not told that it lacks one, and the sign-in and the sign-out are refused
    /// too.</summary>
    [Test]
    public async Task ARequestUnderAnotherNameReachesNoEndpointAndNotTheGate()
    {
        using var anonymous = await SendAsync(HttpMethod.Get, "/api/overview", "attacker.example", withKey: false).ConfigureAwait(false);
        using var thrower = await SendAsync(HttpMethod.Get, "/api/probe/throw", "attacker.example").ConfigureAwait(false);
        using var signIn = await SendAsync(HttpMethod.Post, "/api/session", "attacker.example", withKey: false).ConfigureAwait(false);
        using var signOut = await SendAsync(HttpMethod.Delete, "/api/session", "attacker.example", withKey: false).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            await AssertRefusedAsync(anonymous).ConfigureAwait(false);
            await AssertRefusedAsync(thrower).ConfigureAwait(false);
            await AssertRefusedAsync(signIn).ConfigureAwait(false);
            await AssertRefusedAsync(signOut).ConfigureAwait(false);
            Assert.That(signOut.Headers.Contains("Set-Cookie"), Is.False);
        }
    }

    /// <summary>HTTP/1.0 makes <c>Host</c> optional. A request without one names no service, and is refused as
    /// a request under another name is, whatever <c>AllowedHosts</c> holds.</summary>
    [TestCase("/up")]
    [TestCase("/api/overview")]
    public async Task ARequestWithoutAHostIsRefused(string path)
    {
        var context = await _host.Server.SendAsync(http =>
        {
            http.Request.Method = "GET";
            http.Request.Path = path;
            http.Request.Protocol = "HTTP/1.0";
            http.Request.Headers.Remove("Host");
            http.Request.Headers["X-Api-Key"] = TestCredentials.ApiKey;
        }).ConfigureAwait(false);
        using var reader = new StreamReader(context.Response.Body);
        var text = await reader.ReadToEndAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            AssertRefused((HttpStatusCode)context.Response.StatusCode, context.Response.ContentType,
                context.Response.Headers.CacheControl.ToString(),
                name => context.Response.Headers.TryGetValue(name, out var values) ? values.OfType<string>() : null, text);
        }
    }

    /// <summary>The web defaults register the framework's host filter as a startup filter; the host takes it out, so
    /// the one check of a request's name is the application's.</summary>
    [Test]
    public void TheFrameworksHostFilterIsNotRegistered()
    {
        var filters = _host.Server.Services.GetServices<IStartupFilter>().Select(filter => filter.GetType().Name).ToList();
        Assert.That(filters, Has.None.Contains("HostFiltering"), string.Join(", ", filters));
    }

    /// <summary>A refusal needs no credential, and no quota counts it: a client that sends requests under another
    /// name as fast as it can writes one line, and one more for each minute it goes on, which carries the number
    /// refused in between.</summary>
    [Test]
    public async Task ABurstOfRefusalsWritesOneLineAMinute()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero));
        var logger = new CapturingLogger<HostCheck>();
        await using var app = await TestHost.StartAsync("Production", configure: builder =>
        {
            builder.Services.AddSingleton<TimeProvider>(time);
            builder.Services.AddSingleton<ILogger<HostCheck>>(logger);
        }).ConfigureAwait(false);
        async Task RefuseAsync(int requests)
        {
            for (var request = 0; request < requests; request++)
            {
                using var message = new HttpRequestMessage(HttpMethod.Get, new Uri("/up", UriKind.Relative));
                message.Headers.Host = "attacker.example";
                using var response = await app.Anonymous.SendAsync(message).ConfigureAwait(false);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            }
        }

        await RefuseAsync(300).ConfigureAwait(false);
        var afterTheBurst = logger.Lines.Count;
        time.Advance(HostCheck.LogInterval - TimeSpan.FromSeconds(1));
        await RefuseAsync(1).ConfigureAwait(false);
        var insideTheMinute = logger.Lines.Count;
        time.Advance(TimeSpan.FromSeconds(1));
        await RefuseAsync(2).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterTheBurst, Is.EqualTo(1));
            Assert.That(insideTheMinute, Is.EqualTo(1));
            Assert.That(logger.Lines, Has.Count.EqualTo(2));
            Assert.That(logger.Lines[0].Text, Does.Contain("its Host is attacker.example").And.Contain("; 0 more such requests"));
            Assert.That(logger.Lines[1].Text, Does.Contain("; 300 more such requests"));
            Assert.That(logger.Lines.Select(line => line.Level), Has.All.EqualTo(LogLevel.Warning));
        }
    }

    /// <summary>The error writer logs a refusal at Warning, one line for each; the host check's refusal is the
    /// exception, at Debug, since the check bounds its own lines. The control is another 400.</summary>
    [Test]
    public async Task TheWriterLogsTheHostChecksRefusalAtDebug()
    {
        var provider = new CapturingProvider();
        await using var services = new ServiceCollection()
            .AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(provider))
            .AddSingleton<IHostEnvironment>(new Microsoft.Extensions.Hosting.Internal.HostingEnvironment
            {
                EnvironmentName = "Production",
            })
            .AddOptions()
            .BuildServiceProvider();
        async Task<LogLevel> LevelOfAsync(EnvelopeErrorResult result)
        {
            provider.Levels.Clear();
            var context = new DefaultHttpContext { RequestServices = services };
            context.Response.Body = new MemoryStream();
            await result.ExecuteAsync(context).ConfigureAwait(false);
            Assert.That(context.Response.StatusCode, Is.EqualTo(400));
            return provider.Levels.Single();
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await LevelOfAsync(EnvelopeErrorResult.InvalidHost()).ConfigureAwait(false), Is.EqualTo(LogLevel.Debug));
            Assert.That(await LevelOfAsync(EnvelopeErrorResult.Validation([])).ConfigureAwait(false), Is.EqualTo(LogLevel.Warning));
        }
    }

    private sealed class CapturingProvider : ILoggerProvider, ILogger
    {
        public List<LogLevel> Levels { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Levels.Add(logLevel);

        public void Dispose()
        {
        }
    }

    /// <summary>A second allowed name is served, an IPv6 address in its brackets: the names the start compared with
    /// the certificate are the names the check accepts.</summary>
    [TestCase("localhost:28626", HttpStatusCode.OK)]
    [TestCase("127.0.0.1", HttpStatusCode.OK)]
    [TestCase("[::1]:28626", HttpStatusCode.OK)]
    [TestCase("atr.localhost", HttpStatusCode.OK)]
    [TestCase("127.0.0.2", HttpStatusCode.BadRequest)]
    [TestCase("atr-dev.localhost", HttpStatusCode.BadRequest)]
    public async Task EveryNameOfAllowedHostsIsServed(string host, HttpStatusCode status)
    {
        await using var app = await TestHost.StartAsync("Production", configure: builder =>
            builder.Configuration["AllowedHosts"] = "atr.localhost;localhost;127.0.0.1;[::1]").ConfigureAwait(false);
        var context = await app.Server.SendAsync(http =>
        {
            http.Request.Method = "GET";
            http.Request.Path = "/up";
            http.Request.Headers.Host = host;
        }).ConfigureAwait(false);
        Assert.That(context.Response.StatusCode, Is.EqualTo((int)status));
    }
}
