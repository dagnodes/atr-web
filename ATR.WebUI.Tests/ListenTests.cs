using System.Net;
using ATR.WebUI.Configure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using KestrelServerOptions = Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions;

namespace ATR.WebUI.Tests;

/// <summary>The listen guard: HTTPS on loopback by default, another address only with
/// <c>Listen:AllowNonLoopback</c>. <c>TlsTests</c> covers the listeners themselves.</summary>
[TestFixture]
public sealed class ListenTests
{
    [TestCase("https://127.0.0.1:8443", "127.0.0.1", 8443)]
    [TestCase("https://127.0.0.2:9000/", "127.0.0.2", 9000)]
    [TestCase("https://[::1]:8443", "::1", 8443)]
    [TestCase("https://localhost:8443", null, 8443)]
    [TestCase("https://127.0.0.1", "127.0.0.1", 443)]
    [TestCase("https://127.0.0.1:0", "127.0.0.1", 0)]
    public void ALoopbackUrlIsAccepted(string url, string? address, int port)
    {
        var parsed = Listen.TryParse(new ListenOptions { Url = url });
        Assert.That(parsed, Is.EqualTo(((address is null ? null : IPAddress.Parse(address)), port)));
    }

    [TestCase("https://192.0.2.1:8443")]
    [TestCase("https://0.0.0.0:8443")]
    [TestCase("https://[::]:8443")]
    public void ANonLoopbackAddressNeedsTheFlag(string url)
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Listen.TryParse(new ListenOptions { Url = url }), Is.Null);
            Assert.That(Listen.TryParse(new ListenOptions { Url = url, AllowNonLoopback = true }), Is.Not.Null);
        }
    }

    [TestCase("http://127.0.0.1:8080")]
    [TestCase("http://localhost:8080")]
    [TestCase("https://example.com:8443")]
    [TestCase("https://*:8443")]
    [TestCase("https://+:8443")]
    [TestCase("https://127.0.0.1:8443/app")]
    [TestCase("https://127.0.0.1:8443/?x=1")]
    [TestCase("https://user@127.0.0.1:8443")]
    [TestCase("https://localhost:0")]
    [TestCase("127.0.0.1:8443")]
    [TestCase("")]
    public void AUrlOutsideTheFormIsRefused(string url) =>
        Assert.That(Listen.TryParse(new ListenOptions { Url = url, AllowNonLoopback = true }), Is.Null);

    /// <summary>systemd's sockets belong to the process LISTEN_PID names; another process, such as a child that
    /// inherited the variables, binds Listen:Url instead.</summary>
    [TestCase("4242", "1", 4242, 1)]
    [TestCase("4242", "2", 4242, 2)]
    [TestCase("4242", "1", 4343, 0)]
    [TestCase(null, "1", 4242, 0)]
    [TestCase("4242", null, 4242, 0)]
    [TestCase("4242", "-1", 4242, 0)]
    [TestCase("+4242", "1", 4242, 0)]
    [TestCase("4242", "one", 4242, 0)]
    public void PassedSocketsCountsOnlyThisProcesssSockets(string? listenPid, string? listenFds, int processId,
        int expected) =>
        Assert.That(Listen.PassedSockets(listenPid, listenFds, processId), Is.EqualTo(expected));

    [Test]
    public async Task TheHostDoesNotStartOnANonLoopbackAddress()
    {
        await using var app = TestHost.Build("Production",
            configure: builder => builder.Configuration["Listen:Url"] = "https://192.0.2.1:8443");
        var thrown = await Assert.ThrowsAsync<OptionsValidationException>(() => app.StartAsync()).ConfigureAwait(false);
        Assert.That(thrown!.Message, Does.Contain("Listen:Url"));
    }

    [Test]
    public async Task TheHostDoesNotStartWithAKestrelEndpointSection()
    {
        await using var app = TestHost.Build("Production",
            configure: builder => builder.Configuration["Kestrel:Endpoints:Public:Url"] = "https://0.0.0.0:8443");
        var thrown = await Assert.ThrowsAsync<OptionsValidationException>(() => app.StartAsync()).ConfigureAwait(false);
        Assert.That(thrown!.Message, Does.Contain("Kestrel:Endpoints"));
    }

    /// <summary>The guard's validation alone: the test server binds nothing, and TlsTests binds the listeners.</summary>
    [Test]
    public async Task TheListenGuardAcceptsTheDefaultAndAnAllowedAddress()
    {
        await using var defaults = TestHost.Build("Production");
        await using var allowed = TestHost.Build("Production", configure: builder =>
        {
            builder.Configuration["Listen:Url"] = "https://192.0.2.1:8443";
            builder.Configuration["Listen:AllowNonLoopback"] = "true";
        });
        await defaults.StartAsync().ConfigureAwait(false);
        await allowed.StartAsync().ConfigureAwait(false);
        await defaults.StopAsync().ConfigureAwait(false);
        await allowed.StopAsync().ConfigureAwait(false);
    }

    /// <summary>preferHostingUrls would make Kestrel bind the hosting URLs in place of the HTTPS listeners.</summary>
    [TestCase("true")]
    [TestCase("True")]
    [TestCase("1")]
    public async Task TheHostDoesNotStartWhenHostingUrlsWouldReplaceTheListeners(string value)
    {
        await using var app = TestHost.Build("Production", configure: builder => builder.Configuration["preferHostingUrls"] = value);
        var thrown = await Assert.ThrowsAsync<OptionsValidationException>(() => app.StartAsync()).ConfigureAwait(false);
        Assert.That(thrown!.Message, Does.Contain("preferHostingUrls"));
    }

    /// <summary>The configuration files are read once, so a file changed while the service runs adds no listener and
    /// widens no AllowedHosts past what the start checked.</summary>
    [Test]
    public void TheConfigurationFilesAreReadOnce()
    {
        var files = Program.CreateBuilder([]).Configuration.Sources.OfType<FileConfigurationSource>().ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(files, Is.Not.Empty);
            Assert.That(files.Select(source => source.ReloadOnChange), Has.All.False);
        }
    }

    [Test]
    public async Task KestrelDoesNotNameTheServer()
    {
        await using var app = TestHost.Build("Production");
        Assert.That(app.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value.AddServerHeader, Is.False);
    }

    /// <summary>Host filtering reads <c>AllowedHosts</c> from the shipped appsettings.json, which holds
    /// <c>atr.localhost</c> alone, the name of the certificate and of the session: the loopback names and every other
    /// name are refused before routing. A deployment that allows another name states it beside the
    /// certificate.</summary>
    [TestCase("atr.localhost:28626", HttpStatusCode.OK)]
    [TestCase("ATR.localhost", HttpStatusCode.OK)]
    [TestCase("localhost:28626", HttpStatusCode.BadRequest)]
    [TestCase("127.0.0.1:28626", HttpStatusCode.BadRequest)]
    [TestCase("[::1]:28626", HttpStatusCode.BadRequest)]
    [TestCase("atr-dev.localhost:38610", HttpStatusCode.BadRequest)]
    [TestCase("atr.localhost.example:28626", HttpStatusCode.BadRequest)]
    [TestCase("attacker.example:8080", HttpStatusCode.BadRequest)]
    public async Task HostFilteringAcceptsTheServicesName(string host, HttpStatusCode status)
    {
        await using var app = await TestHost.StartAsync("Production").ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/up", UriKind.Relative));
        request.Headers.Host = host;
        using var response = await app.Client.SendAsync(request).ConfigureAwait(false);
        Assert.That(response.StatusCode, Is.EqualTo(status));
    }

    /// <summary>HTTP/1.0 makes <c>Host</c> optional, and the host filter lets a request without one through unless
    /// <c>AllowEmptyHosts</c> is false: such a request would pass whatever <c>AllowedHosts</c> holds.</summary>
    [Test]
    public async Task HostFilteringRefusesARequestWithoutAHost()
    {
        await using var app = await TestHost.StartAsync("Production").ConfigureAwait(false);
        var context = await app.Server.SendAsync(http =>
        {
            http.Request.Method = "GET";
            http.Request.Path = "/up";
            http.Request.Protocol = "HTTP/1.0";
            http.Request.Headers.Remove("Host");
        }).ConfigureAwait(false);
        Assert.That(context.Response.StatusCode, Is.EqualTo((int)HttpStatusCode.BadRequest));
    }
}
