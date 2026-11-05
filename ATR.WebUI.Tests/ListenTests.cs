using System.Net;
using ATR.WebUI.Configure;
using Microsoft.Extensions.Options;

namespace ATR.WebUI.Tests;

/// <summary>The listen guard: loopback by default, another address only with <c>Listen:AllowNonLoopback</c>.</summary>
[TestFixture]
public sealed class ListenTests
{
    [TestCase("http://127.0.0.1:8080", "127.0.0.1", 8080)]
    [TestCase("http://127.0.0.2:9000/", "127.0.0.2", 9000)]
    [TestCase("http://[::1]:8080", "::1", 8080)]
    [TestCase("http://localhost:8080", null, 8080)]
    [TestCase("http://127.0.0.1", "127.0.0.1", 80)]
    public void ALoopbackUrlIsAccepted(string url, string? address, int port)
    {
        var parsed = Listen.TryParse(new ListenOptions { Url = url });
        Assert.That(parsed, Is.EqualTo(((address is null ? null : IPAddress.Parse(address)), port)));
    }

    [TestCase("http://192.0.2.1:8080")]
    [TestCase("http://0.0.0.0:8080")]
    [TestCase("http://[::]:8080")]
    public void ANonLoopbackAddressNeedsTheFlag(string url)
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Listen.TryParse(new ListenOptions { Url = url }), Is.Null);
            Assert.That(Listen.TryParse(new ListenOptions { Url = url, AllowNonLoopback = true }), Is.Not.Null);
        }
    }

    [TestCase("https://127.0.0.1:8443")]
    [TestCase("http://example.com:8080")]
    [TestCase("http://*:8080")]
    [TestCase("http://+:8080")]
    [TestCase("http://127.0.0.1:8080/app")]
    [TestCase("http://127.0.0.1:8080/?x=1")]
    [TestCase("http://user@127.0.0.1:8080")]
    [TestCase("127.0.0.1:8080")]
    [TestCase("")]
    public void AUrlOutsideTheFormIsRefused(string url) =>
        Assert.That(Listen.TryParse(new ListenOptions { Url = url, AllowNonLoopback = true }), Is.Null);

    [Test]
    public async Task TheHostDoesNotStartOnANonLoopbackAddress()
    {
        await using var app = TestHost.Build("Production",
            configure: builder => builder.Configuration["Listen:Url"] = "http://192.0.2.1:8080");
        var thrown = await Assert.ThrowsAsync<OptionsValidationException>(() => app.StartAsync()).ConfigureAwait(false);
        Assert.That(thrown!.Message, Does.Contain("Listen:Url"));
    }

    [Test]
    public async Task TheHostDoesNotStartWithAKestrelEndpointSection()
    {
        await using var app = TestHost.Build("Production",
            configure: builder => builder.Configuration["Kestrel:Endpoints:Public:Url"] = "http://0.0.0.0:8080");
        var thrown = await Assert.ThrowsAsync<OptionsValidationException>(() => app.StartAsync()).ConfigureAwait(false);
        Assert.That(thrown!.Message, Does.Contain("Kestrel:Endpoints"));
    }

    [Test]
    public async Task TheHostStartsOnTheDefaultAndOnAnAllowedAddress()
    {
        await using var defaults = TestHost.Build("Production");
        await using var allowed = TestHost.Build("Production", configure: builder =>
        {
            builder.Configuration["Listen:Url"] = "http://192.0.2.1:8080";
            builder.Configuration["Listen:AllowNonLoopback"] = "true";
        });
        await defaults.StartAsync().ConfigureAwait(false);
        await allowed.StartAsync().ConfigureAwait(false);
        await defaults.StopAsync().ConfigureAwait(false);
        await allowed.StopAsync().ConfigureAwait(false);
    }
}
