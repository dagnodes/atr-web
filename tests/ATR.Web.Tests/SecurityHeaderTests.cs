using System.Net;

namespace ATR.Web.Tests;

/// <summary>The security headers on every kind of response, <c>no-store</c> on <c>/api</c>, and the SPA fallback.</summary>
[TestFixture]
public sealed class SecurityHeaderTests
{
    private const string IndexMarker = "<!-- spa index -->";

    private string _webRoot = null!;
    private TestHost _host = null!;

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        _webRoot = Directory.CreateTempSubdirectory("atr-web-wwwroot-").FullName;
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

    [TestCase("/", HttpStatusCode.OK, false)]
    [TestCase("/main.js", HttpStatusCode.OK, false)]
    [TestCase("/report/layout", HttpStatusCode.OK, false)]
    [TestCase("/missing.js", HttpStatusCode.NotFound, false)]
    [TestCase("/up", HttpStatusCode.OK, false)]
    [TestCase("/api/overview", HttpStatusCode.OK, true)]
    [TestCase("/api/x", HttpStatusCode.NotFound, true)]
    [TestCase("/api/probe/throw", HttpStatusCode.InternalServerError, true)]
    [TestCase("/api/probe/bind?take=abc", HttpStatusCode.BadRequest, true)]
    [TestCase("/API/reports/status", HttpStatusCode.OK, true)]
    [TestCase("/Api/x", HttpStatusCode.NotFound, true)]
    [TestCase("/API/probe/bind?take=abc", HttpStatusCode.BadRequest, true)]
    public async Task EveryResponseCarriesTheSecurityHeaders(string path, HttpStatusCode status, bool api)
    {
        using var response = await _host.Client.GetAsync(new Uri(path, UriKind.Relative)).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(status));
            Assert.That(response.Headers.GetValues("X-Content-Type-Options"), Is.EqualTo(new[] { "nosniff" }));
            Assert.That(response.Headers.GetValues("X-Frame-Options"), Is.EqualTo(new[] { "DENY" }));
            Assert.That(response.Headers.GetValues("Content-Security-Policy").Single(),
                Does.StartWith("default-src 'self';").And.Contain("frame-ancestors 'none'"));
            Assert.That(response.Headers.GetValues("Referrer-Policy"), Is.EqualTo(new[] { "no-referrer" }));
            Assert.That(response.Headers.GetValues("Cross-Origin-Opener-Policy"), Is.EqualTo(new[] { "same-origin" }));
            Assert.That(response.Headers.GetValues("Cross-Origin-Resource-Policy"), Is.EqualTo(new[] { "same-origin" }));
            Assert.That(response.Headers.GetValues("Permissions-Policy").Single(),
                Does.StartWith("accelerometer=(), ").And.Contain("camera=()").And.Contain("geolocation=()")
                    .And.Contain("microphone=()").And.Contain("payment=()").And.Contain("usb=()"));
            // A year, for this host name alone: neither includeSubDomains nor preload.
            Assert.That(response.Headers.GetValues("Strict-Transport-Security"), Is.EqualTo(new[] { "max-age=31536000" }));
            Assert.That(response.Headers.CacheControl?.NoStore ?? false, Is.EqualTo(api), "no-store on /api alone");
        }
    }

    /// <summary>Development can present a certificate drawn at start, and a browser that stored the policy from
    /// one connection would offer no way past the next start's certificate.</summary>
    [TestCase("/")]
    [TestCase("/up")]
    [TestCase("/api/overview")]
    [TestCase("/api/x")]
    public async Task DevelopmentSendsNoTransportSecurityPolicy(string path)
    {
        await using var development = await TestHost.StartAsync("Development", webRoot: _webRoot).ConfigureAwait(false);
        using var response = await development.Client.GetAsync(new Uri(path, UriKind.Relative)).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.Headers.Contains("Strict-Transport-Security"), Is.False);
            Assert.That(response.Headers.Contains("Permissions-Policy"), Is.True, "the other headers do not depend on it");
            Assert.That(response.Headers.GetValues("X-Content-Type-Options"), Is.EqualTo(new[] { "nosniff" }));
        }
    }

    /// <summary>The transport policy is given for the service's own DNS names. <c>localhost</c> is every local
    /// program's name: a policy for it would take each of their <c>http://localhost</c> ports to HTTPS in that
    /// browser for a year. A browser keeps no policy for an address.</summary>
    [TestCase("atr-eye.localhost:28626", true)]
    [TestCase("ATR-EYE.localhost", true)]
    [TestCase("localhost:28626", false)]
    [TestCase("LocalHost", false)]
    [TestCase("127.0.0.1:28626", false)]
    [TestCase("[::1]:28626", false)]
    public async Task TheTransportPolicyIsForTheServicesOwnNames(string host, bool policy)
    {
        await using var app = await TestHost.StartAsync("Production", configure: builder =>
            builder.Configuration["AllowedHosts"] = "atr-eye.localhost;localhost;127.0.0.1;[::1]").ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/up", UriKind.Relative));
        request.Headers.Host = host;
        using var response = await app.Client.SendAsync(request).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Headers.Contains("Strict-Transport-Security"), Is.EqualTo(policy));
            Assert.That(response.Headers.Contains("Permissions-Policy"), Is.True);
        }
    }

    [TestCase("/")]
    [TestCase("/report/layout")]
    [TestCase("/error/503")]
    public async Task AClientRouteReceivesTheIndex(string path)
    {
        var body = await _host.Client.GetStringAsync(new Uri(path, UriKind.Relative)).ConfigureAwait(false);
        Assert.That(body, Is.EqualTo(IndexMarker));
    }

    [TestCase("/api/x")]
    [TestCase("/api/reports/layout/nope")]
    public async Task AnApiPathIsNotHandedToTheSpa(string path)
    {
        using var response = await _host.Client.GetAsync(new Uri(path, UriKind.Relative)).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/json"));
            Assert.That(await response.Content.ReadAsStringAsync().ConfigureAwait(false), Does.Not.Contain(IndexMarker));
        }
    }
}
