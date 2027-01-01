using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ATR.Web.Platform.Access;
using ATR.Web.Platform.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace ATR.Web.Tests;

/// <summary>Who reaches <c>/api</c>: a request with an API key or a session, and no other. The clock is a
/// <see cref="FakeTimeProvider"/>, so the session's lifetimes are walked in days.</summary>
[TestFixture]
public sealed class AccessTests
{
    // The test server's own origin.
    private const string Origin = TestHost.Origin;
    private const string Cookie = "__Host-atr-session";
    private static readonly DateTimeOffset Start = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    private FakeTimeProvider _time = null!;
    private string _webRoot = null!;
    private TestHost _host = null!;

    [SetUp]
    public async Task StartAsync()
    {
        _time = new FakeTimeProvider(Start);
        _webRoot = Directory.CreateTempSubdirectory("atr-web-wwwroot-").FullName;
        await File.WriteAllTextAsync(Path.Combine(_webRoot, "index.html"), "<!-- spa index -->").ConfigureAwait(false);
        _host = await TestHost.StartAsync("Production", app =>
        {
            Probe.Map(app);
            // An endpoint with an envelope whose path is not under /api.
            app.MapGet("/elsewhere", () => TypedResults.Ok(new GetProbeResponse()))
                .ProducesEnvelope<GetProbeResponse>().WithName("GetProbeElsewhere");
        }, builder =>
        {
            builder.Services.AddSingleton<TimeProvider>(_time);
            // Names beside the session host, which the test pair holds: a key reads under each, a session under
            // atr-eye.localhost alone.
            builder.Configuration["AllowedHosts"] = "atr-eye.localhost;localhost;127.0.0.1;[::1]";
        }, _webRoot).ConfigureAwait(false);
    }

    [TearDown]
    public async Task StopAsync()
    {
        await _host.DisposeAsync().ConfigureAwait(false);
        Directory.Delete(_webRoot, recursive: true);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? apiKey = null,
        string? cookie = null, string? origin = null, object? body = null, string? fetchSite = null)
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

        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        if (fetchSite is not null)
        {
            request.Headers.Add("Sec-Fetch-Site", fetchSite);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await _host.Anonymous.SendAsync(request).ConfigureAwait(false);
    }

    private Task<HttpResponseMessage> GetAsync(string path, string? apiKey = null, string? cookie = null) =>
        SendAsync(HttpMethod.Get, path, apiKey, cookie);

    private Task<HttpResponseMessage> SignInAsync(string? apiKey, string? origin = Origin, string? fetchSite = null) =>
        SendAsync(HttpMethod.Post, "/api/session", origin: origin, body: new { apiKey }, fetchSite: fetchSite);

    /// <summary>The <c>Set-Cookie</c> for the session cookie, lower-cased apart from its value, or null.</summary>
    private static string? SetCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.Single(value => value.StartsWith(Cookie + "=", StringComparison.Ordinal))
            : null;

    /// <summary>The <c>Cookie</c> header a browser would send back for a <c>Set-Cookie</c>.</summary>
    private static string CookieOf(HttpResponseMessage response) => SetCookie(response)!.Split(';')[0];

    private async Task<string> SignedInCookieAsync()
    {
        using var response = await SignInAsync(TestCredentials.ApiKey).ConfigureAwait(false);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return CookieOf(response);
    }

    /// <summary>A cookie for a token the test signs itself, for the test key unless <paramref name="keyId"/> says
    /// otherwise.</summary>
    private static string Token(string prefix, DateTimeOffset signedIn, DateTimeOffset issued, byte[]? key = null,
        string? keyId = null) =>
        Cookie + "=" + new SessionTokens(key ?? TestCredentials.SessionKey).Write(
            new SessionTicket(prefix, keyId ?? TestCredentials.IdOf(TestCredentials.ApiKey), signedIn, issued));

    private static async Task AssertRefusedAsync(HttpResponseMessage response, HttpStatusCode status, string errorCode)
    {
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        Assert.That(response.StatusCode, Is.EqualTo(status), text);
        using var document = JsonDocument.Parse(text);
        Assert.That(document.RootElement.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[] { "responseStatus" }));
        Assert.That(document.RootElement.GetProperty("responseStatus").GetProperty("errorCode").GetString(),
            Is.EqualTo(errorCode));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        Assert.That(response.Headers.GetValues("X-Content-Type-Options"), Is.EqualTo(new[] { "nosniff" }));
    }

    [TestCase("/api/overview")]
    [TestCase("/api/reports")]
    [TestCase("/api/reports/layout")]
    [TestCase("/api/reports/status")]
    [TestCase("/api/reports/layout/records")]
    [TestCase("/api/reports/layout/records?limit=0")]
    [TestCase("/api/reports/nope")]
    [TestCase("/api/probe/ok")]
    [TestCase("/api/probe/throw")]
    [TestCase("/api/x")]
    [TestCase("/api")]
    [TestCase("/api/")]
    [TestCase("/API/overview")]
    [TestCase("/Api/Reports/layout")]
    [TestCase("/api/overview/")]
    [TestCase("/api/session")]
    public async Task AnApiPathWithoutACredentialIsA401(string path)
    {
        using var response = await GetAsync(path).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            await AssertRefusedAsync(response, HttpStatusCode.Unauthorized, "Unauthorized").ConfigureAwait(false);
            Assert.That(response.Headers.WwwAuthenticate.Single().Scheme, Is.EqualTo("ApiKey"));
            Assert.That(SetCookie(response), Is.Null);
        }
    }

    /// <summary>The gate goes by the endpoint as well as by the path, so an endpoint that answers with an envelope
    /// is closed wherever it is mapped.</summary>
    [Test]
    public async Task AnEnvelopeEndpointOutsideApiNeedsACredentialToo()
    {
        using var anonymous = await GetAsync("/elsewhere").ConfigureAwait(false);
        using var withKey = await GetAsync("/elsewhere", TestCredentials.ApiKey).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(anonymous.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(anonymous.Headers.WwwAuthenticate.ToString(), Is.EqualTo("ApiKey realm=\"atr-web\""));
            Assert.That(withKey.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }
    }

    /// <summary>
    /// A path the gate does not read as under <c>/api</c> must not be one routing reads as a report's. The paths
    /// reach the pipeline as written, without the normalisation a URI parser or Kestrel applies first: each one
    /// matches no <c>/api</c> endpoint and receives the client's page, which holds no report.
    /// </summary>
    [TestCase("//api/overview")]
    [TestCase("/./api/overview")]
    [TestCase("/x/../api/overview")]
    [TestCase("/api%2Foverview")]
    [TestCase("/api;x/overview")]
    [TestCase("/ api/overview")]
    public async Task APathSpelledAroundTheGateReachesNoReport(string path)
    {
        var context = await _host.Server.SendAsync(http =>
        {
            http.Request.Method = "GET";
            http.Request.Host = new HostString("atr-eye.localhost");
            http.Request.Path = new PathString(path);
        }).ConfigureAwait(false);
        using var reader = new StreamReader(context.Response.Body);
        var body = await reader.ReadToEndAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(context.Response.StatusCode, Is.EqualTo(200));
            Assert.That(body, Is.EqualTo("<!-- spa index -->"));
        }
    }

    [TestCase("/up", "up")]
    [TestCase("/", "<!-- spa index -->")]
    [TestCase("/report/layout", "<!-- spa index -->")]
    [TestCase("/sign-in", "<!-- spa index -->")]
    public async Task TheLivenessCheckAndTheClientNeedNoCredential(string path, string body)
    {
        using var response = await GetAsync(path).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await response.Content.ReadAsStringAsync().ConfigureAwait(false), Is.EqualTo(body));
        }
    }

    [Test]
    public async Task AnApiKeyInTheHeaderReadsEveryEndpoint()
    {
        string[] paths = ["/api/overview", "/api/reports", "/api/reports/layout", "/api/reports/layout/records", "/api/probe/ok"];
        using (Assert.EnterMultipleScope())
        {
            foreach (var path in paths)
            {
                using var response = await GetAsync(path, TestCredentials.ApiKey).ConfigureAwait(false);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), path);
                Assert.That(SetCookie(response), Is.Null, "a key in the header starts no session");
            }

            using var missing = await GetAsync("/api/x", TestCredentials.ApiKey).ConfigureAwait(false);
            Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "an unknown route is a 404 behind the gate");
        }
    }

    [Test]
    public async Task AKeyTheFileDoesNotHoldIsA401()
    {
        var key = TestCredentials.ApiKey;
        string[] refused =
        [
            TestCredentials.NewKey(),
            key[..^1] + (key[^1] == 'A' ? 'B' : 'A'),
            key.ToUpperInvariant(),
            key[13..],
            " " + key,
            "",
        ];
        using (Assert.EnterMultipleScope())
        {
            foreach (var presented in refused)
            {
                using var response = await GetAsync("/api/overview", presented).ConfigureAwait(false);
                await AssertRefusedAsync(response, HttpStatusCode.Unauthorized, "Unauthorized").ConfigureAwait(false);
            }
        }
    }

    [Test]
    public async Task TwoKeyHeadersAreNotAKey()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/overview", UriKind.Relative));
        request.Headers.Add("X-Api-Key", [TestCredentials.ApiKey, TestCredentials.ApiKey]);
        using var response = await _host.Anonymous.SendAsync(request).ConfigureAwait(false);
        await AssertRefusedAsync(response, HttpStatusCode.Unauthorized, "Unauthorized").ConfigureAwait(false);
    }

    [Test]
    public async Task ARefusedKeyInTheHeaderIsNotRescuedByASession()
    {
        var cookie = await SignedInCookieAsync().ConfigureAwait(false);
        using var response = await GetAsync("/api/overview", TestCredentials.NewKey(), cookie).ConfigureAwait(false);
        await AssertRefusedAsync(response, HttpStatusCode.Unauthorized, "Unauthorized").ConfigureAwait(false);
    }

    [Test]
    public async Task TheKeyIsExchangedForTheSessionCookie()
    {
        using var response = await SignInAsync(TestCredentials.ApiKey).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);
        var attributes = SetCookie(response)!.Split("; ").Skip(1).Select(a => a.ToLowerInvariant()).ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            Assert.That(document.RootElement.GetProperty("result").GetProperty("expiresAt").GetDateTimeOffset(),
                Is.EqualTo(Start.AddDays(90)));
            // Exactly these: a Domain attribute would widen the cookie past this host name, which __Host- forbids.
            Assert.That(attributes, Is.EquivalentTo(new[] { "max-age=2592000", "path=/", "secure", "samesite=strict", "httponly" }));
            Assert.That(body + SetCookie(response), Does.Not.Contain(TestCredentials.ApiKey[13..]), "the key is not echoed");
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        }

        using var read = await GetAsync("/api/overview", cookie: CookieOf(response)).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(SetCookie(read), Is.Null, "a fresh session is not renewed");
        }
    }

    [Test]
    public async Task ARefusedSignInSetsNoCookie()
    {
        using var wrong = await SignInAsync(TestCredentials.NewKey()).ConfigureAwait(false);
        using var absent = await SignInAsync(null).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            await AssertRefusedAsync(wrong, HttpStatusCode.Unauthorized, "Unauthorized").ConfigureAwait(false);
            await AssertRefusedAsync(absent, HttpStatusCode.Unauthorized, "Unauthorized").ConfigureAwait(false);
            Assert.That(SetCookie(wrong), Is.Null);
            Assert.That(SetCookie(absent), Is.Null);
        }
    }

    [Test]
    public async Task ASignInBodyOutsideItsFormIsRefused()
    {
        using var empty = await SendAsync(HttpMethod.Post, "/api/session", origin: Origin, body: new { }).ConfigureAwait(false);
        using var anonymous = await PostTextAsync(_host.Anonymous).ConfigureAwait(false);
        using var withKey = await PostTextAsync(_host.Client).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            await AssertRefusedAsync(empty, HttpStatusCode.BadRequest, "BadRequest").ConfigureAwait(false);
            // A body that is not JSON does not match the sign-in, so routing hands the request to the /api
            // fallback, which carries no mark: the gate asks it for a credential as it asks every unmarked endpoint.
            await AssertRefusedAsync(anonymous, HttpStatusCode.Unauthorized, "Unauthorized").ConfigureAwait(false);
            await AssertRefusedAsync(withKey, HttpStatusCode.NotFound, "NotFound").ConfigureAwait(false);
            Assert.That(new[] { SetCookie(empty), SetCookie(anonymous), SetCookie(withKey) }, Is.All.Null);
        }

        static async Task<HttpResponseMessage> PostTextAsync(HttpClient client)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/session", UriKind.Relative))
            {
                Content = new StringContent("apiKey=" + TestCredentials.ApiKey),
            };
            request.Headers.Add("Origin", Origin);
            return await client.SendAsync(request).ConfigureAwait(false);
        }
    }

    /// <summary>No other site's page signs the browser in: the request names this service's origin, and the
    /// browser's own account of where the request came from agrees when it gives one.</summary>
    [TestCase(null, null)]
    [TestCase("https://atr-eye.localhost:8443", null)]
    [TestCase("http://atr-eye.localhost", null)]
    [TestCase("https://attacker.example", null)]
    [TestCase("https://atr-eye.localhost.attacker.example", null)]
    [TestCase("null", null)]
    [TestCase(Origin, "cross-site")]
    [TestCase(Origin, "same-site")]
    [TestCase(Origin, "none")]
    public async Task ARequestThatIsNotAGetNeedsTheServicesOwnOrigin(string? origin, string? fetchSite)
    {
        var cookie = await SignedInCookieAsync().ConfigureAwait(false);
        using var signIn = await SignInAsync(TestCredentials.ApiKey, origin, fetchSite).ConfigureAwait(false);
        using var signOut = await SendAsync(HttpMethod.Delete, "/api/session", cookie: cookie, origin: origin,
            fetchSite: fetchSite).ConfigureAwait(false);
        using var withKey = await SendAsync(HttpMethod.Post, "/api/overview", TestCredentials.ApiKey, origin: origin,
            fetchSite: fetchSite).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            await AssertRefusedAsync(signIn, HttpStatusCode.Forbidden, "Forbidden").ConfigureAwait(false);
            await AssertRefusedAsync(signOut, HttpStatusCode.Forbidden, "Forbidden").ConfigureAwait(false);
            await AssertRefusedAsync(withKey, HttpStatusCode.Forbidden, "Forbidden").ConfigureAwait(false);
            Assert.That(SetCookie(signIn), Is.Null);
            Assert.That(SetCookie(signOut), Is.Null, "the session is not signed out from another site");
        }
    }

    [TestCase("https://atr-eye.localhost", "same-origin")]
    [TestCase("HTTPS://ATR-EYE.LOCALHOST", null)]
    public async Task TheServicesOwnOriginSignsIn(string origin, string? fetchSite)
    {
        using var response = await SignInAsync(TestCredentials.ApiKey, origin, fetchSite).ConfigureAwait(false);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    /// <summary>
    /// A browser keeps a cookie for a host name and sends it to every port of that name, so a cookie set under
    /// <c>localhost</c> or <c>127.0.0.1</c> would reach every other program that listens there. The service sets and
    /// reads the cookie under <c>Session:Host</c> alone (<c>atr-eye.localhost</c>); a key in the header
    /// reads under every allowed name.
    /// </summary>
    [TestCase("127.0.0.1")]
    [TestCase("[::1]:8080")]
    [TestCase("localhost:28626")]
    public async Task TheSessionLivesUnderOneHostName(string otherHost)
    {
        var cookie = await SignedInCookieAsync().ConfigureAwait(false);
        using var signIn = await OnHostAsync(HttpMethod.Post, "/api/session", origin: "https://" + otherHost,
            body: new { apiKey = TestCredentials.ApiKey }).ConfigureAwait(false);
        using var withCookie = await OnHostAsync(HttpMethod.Get, "/api/overview", cookie: cookie).ConfigureAwait(false);
        using var withKey = await OnHostAsync(HttpMethod.Get, "/api/overview", TestCredentials.ApiKey).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            await AssertRefusedAsync(signIn, HttpStatusCode.Forbidden, "WrongSessionHost").ConfigureAwait(false);
            Assert.That(SetCookie(signIn), Is.Null, "no cookie under another name");
            using var body = JsonDocument.Parse(await signIn.Content.ReadAsStringAsync().ConfigureAwait(false));
            Assert.That(body.RootElement.GetProperty("responseStatus").GetProperty("meta").GetProperty("sessionHost").GetString(),
                Is.EqualTo("atr-eye.localhost"), "the key page shows where to sign in");
            await AssertRefusedAsync(withCookie, HttpStatusCode.Unauthorized, "Unauthorized").ConfigureAwait(false);
            Assert.That(SetCookie(withCookie), Is.Null, "a cookie under another name is not this service's to expire");
            Assert.That(withKey.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        // The refused sign-ins held a valid key and are not failed key checks.
        for (var attempt = 0; attempt < FailedAttempts.Limit; attempt++)
        {
            using var again = await OnHostAsync(HttpMethod.Post, "/api/session", origin: "https://" + otherHost,
                body: new { apiKey = TestCredentials.NewKey() }).ConfigureAwait(false);
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        using var stillChecked = await GetAsync("/api/overview", TestCredentials.ApiKey).ConfigureAwait(false);
        Assert.That(stillChecked.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        async Task<HttpResponseMessage> OnHostAsync(HttpMethod method, string path, string? apiKey = null,
            string? cookie = null, string? origin = null, object? body = null)
        {
            using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
            request.Headers.Host = otherHost;
            if (apiKey is not null)
            {
                request.Headers.Add("X-Api-Key", apiKey);
            }

            if (cookie is not null)
            {
                request.Headers.Add("Cookie", cookie);
            }

            if (origin is not null)
            {
                request.Headers.Add("Origin", origin);
            }

            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            return await _host.Anonymous.SendAsync(request).ConfigureAwait(false);
        }
    }

    [Test]
    public async Task SignOutExpiresTheCookieWithOrWithoutASession()
    {
        var cookie = await SignedInCookieAsync().ConfigureAwait(false);
        using var signedIn = await SendAsync(HttpMethod.Delete, "/api/session", cookie: cookie, origin: Origin).ConfigureAwait(false);
        using var signedOut = await SendAsync(HttpMethod.Delete, "/api/session", origin: Origin).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            foreach (var response in new[] { signedIn, signedOut })
            {
                var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
                Assert.That(body, Is.EqualTo("""{"result":{}}"""));
                var setCookie = SetCookie(response)!.ToLowerInvariant();
                Assert.That(setCookie, Does.StartWith(Cookie.ToLowerInvariant() + "=;"));
                // A browser takes a change to a __Host- cookie only with Secure and Path=/.
                Assert.That(setCookie, Does.Contain("expires=thu, 01 jan 1970").And.Contain("; secure").And.Contain("; path=/"));
            }
        }
    }

    [Test]
    public async Task ASessionIsRenewedInTheSecondHalfOfItsIdleTimeout()
    {
        var cookie = await SignedInCookieAsync().ConfigureAwait(false);
        _time.Advance(TimeSpan.FromDays(15));
        using var firstHalf = await GetAsync("/api/overview", cookie: cookie).ConfigureAwait(false);
        _time.Advance(TimeSpan.FromSeconds(1));
        using var secondHalf = await GetAsync("/api/overview", cookie: cookie).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(firstHalf.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(SetCookie(firstHalf), Is.Null);
            Assert.That(secondHalf.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(SetCookie(secondHalf), Does.Contain("max-age=2592000").And.Contain("httponly").IgnoreCase);
            Assert.That(CookieOf(secondHalf), Is.Not.EqualTo(cookie));
        }

        // The renewed cookie carries the session past the first one's idle end.
        _time.Advance(TimeSpan.FromDays(20));
        using var renewed = await GetAsync("/api/overview", cookie: CookieOf(secondHalf)).ConfigureAwait(false);
        using var original = await GetAsync("/api/overview", cookie: cookie).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(renewed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            await AssertRefusedAsync(original, HttpStatusCode.Unauthorized, "Unauthorized").ConfigureAwait(false);
        }
    }

    [Test]
    public async Task ASessionLeftUnusedForTheIdleTimeoutHasEnded()
    {
        var cookie = await SignedInCookieAsync().ConfigureAwait(false);
        _time.Advance(TimeSpan.FromDays(30) - TimeSpan.FromSeconds(1));
        using var lastSecond = await GetAsync("/api/reports", cookie: cookie).ConfigureAwait(false);
        _time.Advance(TimeSpan.FromSeconds(1));
        using var ended = await GetAsync("/api/reports", cookie: cookie).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(lastSecond.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            await AssertRefusedAsync(ended, HttpStatusCode.Unauthorized, "Unauthorized").ConfigureAwait(false);
            // This answer can reach the browser after the answer of a newer sign-in, whose cookie it would remove.
            Assert.That(SetCookie(ended), Is.Null, "a refused session's answer leaves the cookie alone");
        }
    }

    [Test]
    public async Task ASessionInConstantUseEndsAtItsAbsoluteLifetime()
    {
        var cookie = await SignedInCookieAsync().ConfigureAwait(false);
        HttpResponseMessage response;
        foreach (var day in new[] { 20, 40, 60, 80 })
        {
            _time.SetUtcNow(Start.AddDays(day));
            response = await GetAsync("/api/overview", cookie: cookie).ConfigureAwait(false);
            using (response)
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), $"day {day}");
                // Never past sign-in plus 90 days: on day 80 the cookie has 10 days left, not 30.
                Assert.That(SetCookie(response), Does.Contain(day == 80 ? "max-age=864000;" : "max-age=2592000;").IgnoreCase);
                cookie = CookieOf(response);
            }
        }

        _time.SetUtcNow(Start.AddDays(90) - TimeSpan.FromSeconds(1));
        using var lastSecond = await GetAsync("/api/overview", cookie: cookie).ConfigureAwait(false);
        _time.SetUtcNow(Start.AddDays(90));
        using var ended = await GetAsync("/api/overview", cookie: cookie).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(lastSecond.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            await AssertRefusedAsync(ended, HttpStatusCode.Unauthorized, "Unauthorized").ConfigureAwait(false);
        }
    }

    [Test]
    public async Task ATokenThisServiceWouldNotIssueIsA401()
    {
        var prefix = TestCredentials.PrefixOf(TestCredentials.ApiKey);
        var cases = new Dictionary<string, string>
        {
            ["a key that is not in the key file"] = Token("00000000", Start, Start),
            ["the prefix of a key of the file, and another key's id"] =
                Token(prefix, Start, Start, keyId: TestCredentials.IdOf(TestCredentials.NewKey())),
            ["signed with another session key"] = Token(prefix, Start, Start, new byte[32]),
            ["dated more than a minute after now"] = Token(prefix, Start, Start.AddSeconds(61)),
            ["signed in after now"] = Token(prefix, Start.AddDays(1), Start.AddDays(1)),
            ["idle since before the timeout"] = Token(prefix, Start.AddDays(-31), Start.AddDays(-30)),
            ["renewed past the absolute lifetime"] = Token(prefix, Start.AddDays(-90), Start),
            ["not a token"] = Cookie + "=abc",
            ["empty"] = Cookie + "=",
        };
        using (Assert.EnterMultipleScope())
        {
            foreach (var (label, cookie) in cases)
            {
                using var response = await GetAsync("/api/overview", cookie: cookie).ConfigureAwait(false);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), label);
            }

            using var valid = await GetAsync("/api/overview", cookie: Token(prefix, Start.AddDays(-1), Start)).ConfigureAwait(false);
            Assert.That(valid.StatusCode, Is.EqualTo(HttpStatusCode.OK), "the control: a token as the service issues it");
            // A clock that stepped back by up to a minute since the token was issued does not sign the browser out.
            using var skewed = await GetAsync("/api/overview", cookie: Token(prefix, Start, Start.AddSeconds(60))).ConfigureAwait(false);
            Assert.That(skewed.StatusCode, Is.EqualTo(HttpStatusCode.OK), "dated a minute after now");
        }
    }

    [Test]
    public async Task RefusedKeysStopEveryKeyCheckForTheRestOfTheMinute()
    {
        var cookie = await SignedInCookieAsync().ConfigureAwait(false);
        for (var attempt = 0; attempt < FailedAttempts.Limit; attempt++)
        {
            // Both ways of presenting a key count against the one limit.
            using var refused = attempt % 2 == 0
                ? await GetAsync("/api/overview", TestCredentials.NewKey()).ConfigureAwait(false)
                : await SignInAsync(TestCredentials.NewKey()).ConfigureAwait(false);
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), $"attempt {attempt}");
            _time.Advance(TimeSpan.FromSeconds(1));
        }

        using var header = await GetAsync("/api/overview", TestCredentials.ApiKey).ConfigureAwait(false);
        using var signIn = await SignInAsync(TestCredentials.ApiKey).ConfigureAwait(false);
        using var session = await GetAsync("/api/overview", cookie: cookie).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            await AssertRefusedAsync(header, HttpStatusCode.TooManyRequests, "TooManyRequests").ConfigureAwait(false);
            await AssertRefusedAsync(signIn, HttpStatusCode.TooManyRequests, "TooManyRequests").ConfigureAwait(false);
            Assert.That(header.Headers.RetryAfter?.Delta, Is.EqualTo(TimeSpan.FromSeconds(50)));
            Assert.That(SetCookie(signIn), Is.Null, "a valid key is not checked either");
            Assert.That(session.StatusCode, Is.EqualTo(HttpStatusCode.OK), "an open session is not a key check");
        }

        _time.Advance(TimeSpan.FromSeconds(50));
        using var after = await GetAsync("/api/overview", TestCredentials.ApiKey).ConfigureAwait(false);
        Assert.That(after.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task AcceptedKeysDoNotCountAgainstTheLimit()
    {
        for (var request = 0; request < 3 * FailedAttempts.Limit; request++)
        {
            using var response = await GetAsync("/api/reports", TestCredentials.ApiKey).ConfigureAwait(false);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }
    }

    /// <summary>
    /// A prefix is 32 bits and unique only among the keys of the file at one moment, so a key drawn after another
    /// was removed can carry the removed key's prefix. The removed key's sessions stay ended: a token names its key
    /// by the first 128 bits of the key's hash as well.
    /// </summary>
    [Test]
    public async Task ARemovedKeysSessionStaysEndedWhenANewKeyTakesItsPrefix()
    {
        var removed = TestCredentials.NewKey();
        var successor = removed[..13] + TestCredentials.NewKey()[13..];
        var directory = TestCredentials.Write(TestCredentials.Line("tests", successor) + "\n", TestCredentials.SessionKey);
        await using var host = await TestHost.StartAsync("Production", configure: builder =>
        {
            builder.Configuration["CREDENTIALS_DIRECTORY"] = directory;
            builder.Services.AddSingleton<TimeProvider>(_time);
        }).ConfigureAwait(false);
        var prefix = TestCredentials.PrefixOf(removed);

        using var old = await ReadAsync(Token(prefix, Start, Start, keyId: TestCredentials.IdOf(removed))).ConfigureAwait(false);
        using var current = await ReadAsync(Token(prefix, Start, Start, keyId: TestCredentials.IdOf(successor))).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(TestCredentials.PrefixOf(successor), Is.EqualTo(prefix), "the two keys share the prefix");
            Assert.That(old.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(current.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        async Task<HttpResponseMessage> ReadAsync(string cookie)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/overview", UriKind.Relative));
            request.Headers.Add("Cookie", cookie);
            return await host.Anonymous.SendAsync(request).ConfigureAwait(false);
        }
    }

    /// <summary>A flood of refused checks writes one line when the limit is reached, not one per request, and one
    /// more each time the limit is reached again.</summary>
    [Test]
    public void StoppedKeyChecksAreLoggedOncePerTimeTheLimitIsReached()
    {
        var logger = new ListLogger<AccessGate>();
        var gate = new AccessGate(
            ApiKeyStore.Parse(TestCredentials.Line("tests", TestCredentials.ApiKey) + "\n"),
            new SessionTokens(TestCredentials.SessionKey), new FailedAttempts(_time),
            new RequestQuota(Options.Create(new RequestQuotaOptions()), _time),
            Options.Create(new BrowserSessionOptions()), _time, logger);
        for (var check = 0; check < FailedAttempts.Limit + 50; check++)
        {
            gate.CheckKey(new DefaultHttpContext(), "not a key");
        }

        var stopped = logger.Lines.Count(line => line.Contains("are not checked", StringComparison.Ordinal));
        _time.Advance(FailedAttempts.Window);
        for (var check = 0; check < FailedAttempts.Limit + 50; check++)
        {
            gate.CheckKey(new DefaultHttpContext(), "not a key");
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(stopped, Is.EqualTo(1));
            Assert.That(logger.Lines.Count(line => line.Contains("are not checked", StringComparison.Ordinal)), Is.EqualTo(2));
            Assert.That(logger.Lines.Count(line => line.Contains("refused, prefix", StringComparison.Ordinal)),
                Is.EqualTo(2 * FailedAttempts.Limit), "one line for each key that was looked at");
        }
    }

    /// <summary>The gate closes every endpoint that is not marked; this pins which ones are.</summary>
    [Test]
    public void OnlyTheSessionEndpointsAnswerWithoutACredential()
    {
        using var scope = _host.Server.Services.CreateScope();
        var anonymous = scope.ServiceProvider.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .Where(endpoint => endpoint.Metadata.GetMetadata<AnonymousAccessMetadata>() is not null)
            .Select(endpoint => endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName);
        Assert.That(anonymous, Is.EquivalentTo(new[] { "CreateSession", "DeleteSession" }));
    }

    /// <summary>The sign-in answers before a credential is checked, so the server reads a body no longer than a key
    /// needs. Kestrel enforces the limit (413); the test server has no body limit to set, so this pins the endpoint's
    /// declaration.</summary>
    [Test]
    public void TheSignInDeclaresItsBodyLimit()
    {
        using var scope = _host.Server.Services.CreateScope();
        var limits = scope.ServiceProvider.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .Where(endpoint => endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == "CreateSession")
            .Select(endpoint => endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize);
        Assert.That(limits, Is.EqualTo(new long?[] { 1024 }));
    }

    /// <summary>What the gate logs about a key is its prefix: the secret part of a refused key, which may be a real
    /// key with one mistyped character, does not reach the log.</summary>
    [Test]
    public void ARefusedKeyIsLoggedByItsPrefixAlone()
    {
        var logger = new ListLogger<AccessGate>();
        var gate = new AccessGate(
            ApiKeyStore.Parse(TestCredentials.Line("tests", TestCredentials.ApiKey) + "\n"),
            new SessionTokens(TestCredentials.SessionKey), new FailedAttempts(_time),
            new RequestQuota(Options.Create(new RequestQuotaOptions()), _time),
            Options.Create(new BrowserSessionOptions()), _time, logger);
        var mistyped = TestCredentials.ApiKey[..^1] + (TestCredentials.ApiKey[^1] == 'A' ? 'B' : 'A');
        var (key, refusal) = gate.CheckKey(new DefaultHttpContext(), mistyped);
        var (none, malformed) = gate.CheckKey(new DefaultHttpContext(), "secret that is not a key");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(key, Is.Null);
            Assert.That(refusal!.StatusCode, Is.EqualTo(401));
            Assert.That(none, Is.Null);
            Assert.That(malformed!.StatusCode, Is.EqualTo(401));
            Assert.That(logger.Lines, Has.Count.EqualTo(2));
            Assert.That(logger.Lines[0], Does.Contain(TestCredentials.PrefixOf(mistyped)).And.Not.Contain(mistyped[13..][..16]));
            Assert.That(logger.Lines[1], Does.Contain("malformed").And.Not.Contain("secret that"));
        }
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception));
    }
}

/// <summary>The host does not start without credentials it can check a request against.</summary>
[TestFixture]
public sealed class CredentialStartTests
{
    private static readonly string GoodKeys = TestCredentials.Line("tests", TestCredentials.NewKey()) + "\n";

    private static WebApplication Build(string directory, Action<WebApplicationBuilder>? configure = null) =>
        TestHost.Build("Production", configure: builder =>
        {
            builder.Configuration["CREDENTIALS_DIRECTORY"] = directory;
            configure?.Invoke(builder);
        });

    /// <summary>The message of an unset variable ends with the host's sentence, which names its unit.</summary>
    [TestCase("", "CREDENTIALS_DIRECTORY is not set: atr-web-eye.service passes api-keys and session-key")]
    [TestCase("credentials", "CREDENTIALS_DIRECTORY must be an absolute path.")]
    public async Task TheHostDoesNotStartWithoutAnAbsoluteCredentialsDirectory(string directory, string reason)
    {
        await using var app = Build(directory);
        var thrown = await Assert.ThrowsAsync<OptionsValidationException>(() => app.StartAsync()).ConfigureAwait(false);
        Assert.That(thrown!.Message, Does.Contain(reason));
    }

    [Test]
    public async Task TheHostDoesNotStartWithoutACertificateOutsideDevelopment()
    {
        await using var app = Build(TestCredentials.Directory, builder => builder.Services.AddSingleton(new TlsFiles([], _ => [])));
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync()).ConfigureAwait(false);
        // The platform's statement, then the sentence for this installation: its unit and its directory.
        Assert.That(thrown!.Message, Does.Contain("No TLS certificate was passed: CREDENTIALS_DIRECTORY holds no tls_ file. ")
            .And.Contain("atr-web-eye.service loads /etc/atr-web/eye/ws-certs.d with LoadCredential=tls:"));
    }

    [Test]
    public async Task DevelopmentDrawsACertificateWhenNoneIsPassed()
    {
        await using var app = TestHost.Build("Development",
            configure: builder => builder.Services.AddSingleton(new TlsFiles([], _ => [])));
        await app.StartAsync().ConfigureAwait(false);
        Assert.That(app.Services.GetRequiredService<ServerCertificate>().IsEphemeral, Is.True);
        await app.StopAsync().ConfigureAwait(false);
    }

    [Test]
    public async Task TheHostStartsWithAKeyFileAndA32ByteSessionKey()
    {
        await using var app = Build(TestCredentials.Write("# the operator's key\n" + GoodKeys, new byte[32]));
        await app.StartAsync().ConfigureAwait(false);
        await app.StopAsync().ConfigureAwait(false);
    }

    [Test]
    public async Task TheHostDoesNotStartWithoutAKey()
    {
        var secret = TestCredentials.NewKey();
        var cases = new Dictionary<string, string>
        {
            ["no key file"] = TestCredentials.Write(null, new byte[32]),
            ["an empty key file"] = TestCredentials.Write("", new byte[32]),
            ["comments alone"] = TestCredentials.Write("# revoked\n", new byte[32]),
            ["a plain key where a hash line belongs"] = TestCredentials.Write(secret + "\n", new byte[32]),
            ["an oversized key file"] = TestCredentials.Write(new string('#', 64 * 1024 + 1), new byte[32]),
        };
        using (Assert.EnterMultipleScope())
        {
            foreach (var (label, directory) in cases)
            {
                await using var app = Build(directory);
                var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync(), label).ConfigureAwait(false);
                Assert.That(thrown!.Message, Does.Contain(Path.Combine(directory, "api-keys")).And.Not.Contain(secret[13..]), label);
            }
        }
    }

    [Test]
    public async Task TheHostDoesNotStartWithoutASessionKeyOf32Bytes()
    {
        var cases = new Dictionary<string, string>
        {
            ["no session key"] = TestCredentials.Write(GoodKeys, null),
            ["an empty session key"] = TestCredentials.Write(GoodKeys, []),
            ["31 bytes"] = TestCredentials.Write(GoodKeys, new byte[31]),
            ["an oversized session key"] = TestCredentials.Write(GoodKeys, new byte[4097]),
        };
        using (Assert.EnterMultipleScope())
        {
            foreach (var (label, directory) in cases)
            {
                await using var app = Build(directory);
                var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync(), label).ConfigureAwait(false);
                Assert.That(thrown!.Message, Does.Contain(Path.Combine(directory, "session-key")), label);
            }
        }
    }

    /// <summary>The platform has no session host of its own, since two applications under one name would receive each
    /// other's cookie: an application that states none does not start, and ATR Web Eye's settings state its
    /// name.</summary>
    [Test]
    public async Task TheApplicationStatesTheSessionHost()
    {
        await using var app = Build(TestCredentials.Directory);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(new BrowserSessionOptions().Host, Is.Empty);
            Assert.That(app.Configuration["Session:Host"], Is.EqualTo("atr-eye.localhost"));
        }
    }

    [TestCase("Session:IdleTimeoutDays", "0", "IdleTimeoutDays")]
    [TestCase("Session:IdleTimeoutDays", "91", "must not exceed")]
    [TestCase("Session:AbsoluteLifetimeDays", "0", "AbsoluteLifetimeDays")]
    [TestCase("Session:AbsoluteLifetimeDays", "3651", "AbsoluteLifetimeDays")]
    [TestCase("Session:Host", "", "Host")]
    [TestCase("Session:Host", "atr-eye.localhost:28626", "Session:Host")]
    [TestCase("Session:Host", "http://atr-eye.localhost", "Session:Host")]
    public async Task TheHostDoesNotStartWithASessionSettingOutsideItsRange(string key, string value, string named)
    {
        await using var app = Build(TestCredentials.Directory, builder => builder.Configuration[key] = value);
        var thrown = await Assert.ThrowsAsync<OptionsValidationException>(() => app.StartAsync()).ConfigureAwait(false);
        Assert.That(thrown!.Message, Does.Contain(named));
    }

    [Test]
    public async Task TheHostDoesNotStartWithALifetimeThatIsNotANumber()
    {
        await using var app = Build(TestCredentials.Directory,
            builder => builder.Configuration["Session:IdleTimeoutDays"] = "thirty");
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync()).ConfigureAwait(false);
        Assert.That(thrown!.Message, Does.Contain("Session:IdleTimeoutDays"));
    }

    [Test]
    public async Task EqualLifetimesAreAccepted()
    {
        await using var app = Build(TestCredentials.Directory, builder =>
        {
            builder.Configuration["Session:IdleTimeoutDays"] = "1";
            builder.Configuration["Session:AbsoluteLifetimeDays"] = "1";
        });
        await app.StartAsync().ConfigureAwait(false);
        await app.StopAsync().ConfigureAwait(false);
    }
}
