using System.Net;
using ATR.Web.Eye;
using ATR.Web.Platform.Configure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using KestrelServerOptions = Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions;

namespace ATR.Web.Tests;

/// <summary>The listen guard: HTTPS on loopback by default, another address only with
/// <c>Listen:AllowNonLoopback</c>, and the server's limits. <c>TlsTests</c> covers the listeners themselves and
/// <c>HostCheckTests</c> the names they answer under.</summary>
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
        var isParsed = Listen.TryParse(new ListenOptions { Url = url }, out var parsedAddress, out var parsedPort);
        Assert.That((isParsed, parsedAddress, parsedPort),
            Is.EqualTo((true, address is null ? null : IPAddress.Parse(address), port)));
    }

    [TestCase("https://192.0.2.1:8443")]
    [TestCase("https://0.0.0.0:8443")]
    [TestCase("https://[::]:8443")]
    public void ANonLoopbackAddressNeedsTheFlag(string url)
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That((Listen.TryParse(new ListenOptions { Url = url }, out var address, out var port), address, port),
                Is.EqualTo((false, (IPAddress?)null, 0)), "a refused address is not handed out");
            Assert.That(Listen.TryParse(new ListenOptions { Url = url, AllowNonLoopback = true }, out _, out _), Is.True);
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
        Assert.That(Listen.TryParse(new ListenOptions { Url = url, AllowNonLoopback = true }, out _, out _), Is.False);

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
        // The platform's statement, then the host's sentence, which names its socket unit.
        Assert.That(thrown!.Message, Does.Contain("Kestrel:Endpoints is not supported: set Listen:Url. ")
            .And.Contain("atr-web-eye.socket"));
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

    /// <summary>The server's limits are sized to this API in code. Kestrel binds no <c>Kestrel:Limits</c> section by
    /// itself, so a configuration that names one changes none of them. The minimum download speed is the one with
    /// a setting, under a key of its own.</summary>
    [Test]
    public async Task TheServersLimitsAreTheCodesAndNoSettingLoosensThem()
    {
        await using var app = TestHost.Build("Production", configure: builder =>
        {
            builder.Configuration["Kestrel:Limits:MaxConcurrentConnections"] = "5000";
            builder.Configuration["Kestrel:Limits:MaxRequestBodySize"] = "30000000";
            builder.Configuration["Kestrel:Limits:MaxRequestHeadersTotalSize"] = "65536";
            builder.Configuration["Kestrel:Limits:KeepAliveTimeout"] = "01:00:00";
            builder.Configuration["Kestrel:Limits:MinResponseDataRate:BytesPerSecond"] = "1";
        });
        var limits = app.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value.Limits;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(limits.MaxConcurrentConnections, Is.EqualTo(100));
            Assert.That(limits.MaxConcurrentUpgradedConnections, Is.Zero);
            Assert.That(limits.MaxRequestBodySize, Is.EqualTo(1024));
            Assert.That(limits.MaxRequestLineSize, Is.EqualTo(2048));
            Assert.That(limits.MaxRequestHeadersTotalSize, Is.EqualTo(8192));
            Assert.That(limits.MaxRequestHeaderCount, Is.EqualTo(50));
            Assert.That(limits.MaxRequestBufferSize, Is.EqualTo(16384));
            Assert.That(limits.RequestHeadersTimeout, Is.EqualTo(TimeSpan.FromSeconds(10)));
            Assert.That(limits.KeepAliveTimeout, Is.EqualTo(TimeSpan.FromSeconds(90)));
            Assert.That(limits.MinResponseDataRate?.BytesPerSecond, Is.EqualTo(32_000));
            Assert.That(limits.MinResponseDataRate?.GracePeriod, Is.EqualTo(TimeSpan.FromSeconds(30)));
        }
    }

    private static DownloadRate RateOf(int kbitPerSecond) =>
        new(Options.Create(new DownloadOptions { MinKbitPerSecond = kbitPerSecond }));

    /// <summary>An answer has its length at the minimum download speed to be sent, and 30 seconds at the least, which
    /// is the time of 960,000 bytes at the default of 256 kbit/s, or 32,000 bytes a second.</summary>
    [TestCase(256, 0, 30)]
    [TestCase(256, 1082, 30)]
    [TestCase(256, 960_000, 30)]
    [TestCase(256, 992_000, 31)]
    [TestCase(256, 12_000_000, 375)]
    [TestCase(16, 60_000, 30)]
    [TestCase(16, 12_000_000, 6000)]
    [TestCase(100_000, 12_000_000, 30)]
    [TestCase(100_000, 1_250_000_000, 100)]
    public void AnAnswerHasItsLengthAtTheMinimumSpeedAndTheGracePeriodAtTheLeast(int kbitPerSecond, long bytes, int seconds) =>
        Assert.That(RateOf(kbitPerSecond).GetSendTimeout(bytes), Is.EqualTo(TimeSpan.FromSeconds(seconds)));

    /// <summary>The setting reaches the listener and the time of a whole answer as one rate.</summary>
    [TestCase("16", 2_000)]
    [TestCase("1000", 125_000)]
    [TestCase("100000", 12_500_000)]
    public async Task TheMinimumDownloadSpeedIsOneRateForTheListenerAndForAWholeAnswer(string value, int bytesPerSecond)
    {
        await using var app = TestHost.Build("Production",
            configure: builder => builder.Configuration["Download:MinKbitPerSecond"] = value);
        var limits = app.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value.Limits;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(limits.MinResponseDataRate?.BytesPerSecond, Is.EqualTo(bytesPerSecond));
            Assert.That(limits.MinResponseDataRate?.GracePeriod, Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(app.Services.GetRequiredService<DownloadRate>().GetSendTimeout(bytesPerSecond * 45L),
                Is.EqualTo(TimeSpan.FromSeconds(45)));
        }
    }

    /// <summary>The range is the code's, so no setting takes the floor away.</summary>
    [TestCase("15")]
    [TestCase("0")]
    [TestCase("-1")]
    [TestCase("100001")]
    [TestCase("slow")]
    [TestCase("256.5")]
    public async Task TheHostDoesNotStartWithADownloadSpeedOutsideItsRange(string value)
    {
        await using var app = TestHost.Build("Production",
            configure: builder => builder.Configuration["Download:MinKbitPerSecond"] = value);
        Assert.That(async () => await app.StartAsync().ConfigureAwait(false),
            Throws.InstanceOf<Exception>().With.Message.Contains("MinKbitPerSecond"));
    }

    /// <summary>No proxy stands in front of the service. With <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED=true</c> the
    /// framework would take a client's address and scheme from headers any local process can send.</summary>
    [TestCase("true")]
    [TestCase("True")]
    [TestCase("TRUE")]
    public async Task TheHostDoesNotStartWithForwardedHeadersEnabled(string value)
    {
        await using var app = TestHost.Build("Production",
            configure: builder => builder.Configuration["ForwardedHeaders_Enabled"] = value);
        var thrown = await Assert.ThrowsAsync<OptionsValidationException>(() => app.StartAsync()).ConfigureAwait(false);
        Assert.That(thrown!.Message, Does.Contain("ASPNETCORE_FORWARDEDHEADERS_ENABLED"));
    }

    [TestCase("false")]
    [TestCase("")]
    public async Task TheHostStartsWithForwardedHeadersSwitchedOff(string value)
    {
        await using var app = TestHost.Build("Production",
            configure: builder => builder.Configuration["ForwardedHeaders_Enabled"] = value);
        await app.StartAsync().ConfigureAwait(false);
        await app.StopAsync().ConfigureAwait(false);
    }

    /// <summary>The variable reaches the configuration under the key the start checks, as the framework reads
    /// it.</summary>
    [Test]
    public void TheForwardedHeadersVariableIsTheKeyTheStartChecks()
    {
        const string Variable = "ASPNETCORE_FORWARDEDHEADERS_ENABLED";
        var before = Environment.GetEnvironmentVariable(Variable);
        Environment.SetEnvironmentVariable(Variable, "true");
        try
        {
            Assert.That(Program.CreateBuilder([]).Configuration["ForwardedHeaders_Enabled"], Is.EqualTo("true"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(Variable, before);
        }
    }
}
