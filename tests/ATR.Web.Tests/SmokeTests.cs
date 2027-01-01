using System.Net;
using ATR.Web.Eye;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace ATR.Web.Tests;

[TestFixture]
public sealed class SmokeTests
{
    private WebApplicationFactory<Program> _factory = null!;

    [OneTimeSetUp]
    public void StartApp() => _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        builder.UseSetting("CREDENTIALS_DIRECTORY", TestCredentials.Directory));

    [OneTimeTearDown]
    public void StopApp() => _factory.Dispose();

    [Test]
    public async Task UpReturnsPlainTextUp()
    {
        // The shipped AllowedHosts holds atr-eye.localhost alone; Development presents a certificate drawn at start.
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = TestHost.BaseAddress });

        using var response = await client.GetAsync(new Uri("/up", UriKind.Relative)).ConfigureAwait(false);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("text/plain"));
        Assert.That(await response.Content.ReadAsStringAsync().ConfigureAwait(false), Is.EqualTo("up"));
    }
}
