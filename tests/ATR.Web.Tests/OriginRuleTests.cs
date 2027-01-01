using System.Net;
using System.Net.Http.Json;

namespace ATR.Web.Tests;

/// <summary>
/// The same-origin rule of the sign-in and the sign-out under the names a browser uses: the installed service's,
/// the development backend's, and the development name on the port <c>ng serve</c> serves, whose proxy forwards the
/// page's <c>Host</c>. In each, the page's own origin signs in and out, and no other origin does: not the other
/// name, not the same name on another port, not the same name over HTTP.
/// </summary>
[TestFixture("atr-eye.localhost", 28626)]
[TestFixture("atr-eye-dev.localhost", 38610)]
[TestFixture("atr-eye-dev.localhost", 4200)]
public sealed class OriginRuleTests(string name, int port)
{
    private TestHost _host = null!;

    private string Authority => $"{name}:{port}";

    private string Origin => "https://" + Authority;

    [OneTimeSetUp]
    public async Task StartAsync() =>
        _host = await TestHost.StartAsync("Production", configure: builder =>
        {
            // As appsettings.json ships them for the installed name, and as launchSettings.json sets them for the
            // development name.
            builder.Configuration["AllowedHosts"] = name;
            builder.Configuration["Session:Host"] = name;
        }).ConfigureAwait(false);

    [OneTimeTearDown]
    public ValueTask StopAsync() => _host.DisposeAsync();

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string? origin, string? fetchSite = null)
    {
        using var request = new HttpRequestMessage(method, new Uri("/api/session", UriKind.Relative));
        request.Headers.Host = Authority;
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        if (fetchSite is not null)
        {
            request.Headers.Add("Sec-Fetch-Site", fetchSite);
        }

        if (method == HttpMethod.Post)
        {
            request.Content = JsonContent.Create(new { apiKey = TestCredentials.ApiKey });
        }

        return await _host.Anonymous.SendAsync(request).ConfigureAwait(false);
    }

    [TestCase(null)]
    [TestCase("same-origin")]
    public async Task ThePagesOwnOriginSignsInAndOut(string? fetchSite)
    {
        using var signIn = await SendAsync(HttpMethod.Post, Origin, fetchSite).ConfigureAwait(false);
        using var signOut = await SendAsync(HttpMethod.Delete, Origin, fetchSite).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(signIn.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(signIn.Headers.GetValues("Set-Cookie").Single(), Does.StartWith("__Host-atr-session="));
            Assert.That(signOut.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }
    }

    [Test]
    public async Task NoOtherOriginSignsInOrOut()
    {
        var other = name == "atr-eye.localhost" ? "atr-eye-dev.localhost:38610" : "atr-eye.localhost:28626";
        var origins = new (string? Origin, string? FetchSite)[]
        {
            (null, null),
            ("https://" + other, null),
            ($"https://{name}:{port + 1}", null),
            ("https://" + name, null),
            ("http://" + Authority, null),
            ($"https://x.{Authority}", null),
            (Origin, "same-site"),
            (Origin, "cross-site"),
            (Origin, "none"),
        };
        using (Assert.EnterMultipleScope())
        {
            foreach (var (origin, fetchSite) in origins)
            {
                foreach (var method in new[] { HttpMethod.Post, HttpMethod.Delete })
                {
                    using var response = await SendAsync(method, origin, fetchSite).ConfigureAwait(false);
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden),
                        $"{method} with Origin {origin ?? "absent"} and Sec-Fetch-Site {fetchSite ?? "absent"}");
                    Assert.That(response.Headers.Contains("Set-Cookie"), Is.False);
                }
            }
        }
    }
}
