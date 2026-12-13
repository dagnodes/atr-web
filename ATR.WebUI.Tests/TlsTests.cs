using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using ATR.WebUI.Configure;
using ATR.WebUI.ServiceInterface.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace ATR.WebUI.Tests;

/// <summary>
/// The listeners over Kestrel itself, on ephemeral loopback ports: the address <c>Listen:Url</c> names, and sockets
/// passed as systemd passes them. Every listener speaks TLS 1.3 and HTTP/1.1 alone and presents the selected pair
/// with its intermediates, which a client that trusts the root alone verifies without a cached intermediate or
/// a network.
/// </summary>
[TestFixture]
public sealed class TlsTests
{
    private static readonly string[] AtrLocalhost = ["atr.localhost"];
    private static readonly TestPair Root = TestPki.Root("ATR Web TLS Test Root");
    private static readonly TestPair Intermediate = TestPki.Intermediate(Root, "ATR Web TLS Test Intermediate");
    private static readonly TestPair Leaf = TestPki.Leaf(Intermediate, AtrLocalhost);
    private static readonly TlsFiles Chain = TestPki.TlsFilesOf(TestPki.Files("50-operator", Leaf, [Intermediate], Root));

    private sealed record Listener(WebApplication App, IReadOnlyList<int> Ports) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    /// <summary>A handshake as the client saw it: the leaf, every certificate the server sent (the leaf first), the
    /// protocol and the application protocol.</summary>
    private sealed record Handshake(X509Certificate2 Leaf, IReadOnlyList<X509Certificate2> Sent, SslProtocols Protocol,
        SslApplicationProtocol Application);

    // Every wait of a test is bounded, so a listener that stops answering fails the test instead of the run.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    /// <summary>Starts the application on Kestrel with <paramref name="sockets"/> passed, or on an ephemeral port of
    /// <c>Listen:Url</c> without them. The sockets' descriptors pass to Kestrel, which closes them: their handles are
    /// marked invalid and the sockets are never disposed, since a dispose shuts a socket down through its
    /// descriptor whatever the handle's state.</summary>
    private static async Task<Listener> StartAsync(int sockets = 0, TlsFiles? tls = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Configuration["Snapshots:Root"] = RepositoryPaths.Fixture("clean");
        builder.Configuration["CREDENTIALS_DIRECTORY"] = TestCredentials.Directory;
        builder.Configuration["Listen:Url"] = "https://127.0.0.1:0";
        builder.Services.AddSingleton(tls ?? Chain);
        var ports = new List<int>();
        if (sockets > 0)
        {
            var handles = new List<ulong>();
            for (var index = 0; index < sockets; index++)
            {
#pragma warning disable CA2000 // Kestrel owns the descriptor; see the summary.
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
#pragma warning restore CA2000
                socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                socket.Listen();
                ports.Add(((IPEndPoint)socket.LocalEndPoint!).Port);
                handles.Add((ulong)socket.SafeHandle.DangerousGetHandle());
                socket.SafeHandle.SetHandleAsInvalid();
            }

            builder.Services.AddSingleton(new SystemdSockets(handles));
        }

        var app = Program.Build(builder);
        try
        {
            await app.StartAsync().ConfigureAwait(false);
        }
        catch
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        if (sockets == 0)
        {
            ports.AddRange(app.Urls.Select(url => new Uri(url).Port));
        }

        return new Listener(app, ports);
    }

    /// <summary>A client that trusts <see cref="Root"/> alone, with no network, that reaches
    /// <c>https://atr.localhost:&lt;port&gt;</c> on the loopback address.</summary>
    private static HttpClient ClientFor(int port)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, cancellationToken) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), cancellationToken).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
            SslOptions = new SslClientAuthenticationOptions { CertificateChainPolicy = TrustingTheRootAlone() },
        };
        return new HttpClient(handler) { BaseAddress = new Uri($"https://atr.localhost:{port}/"), Timeout = Wait };
    }

    /// <summary>The validation of a client that trusts <see cref="Root"/> alone and has no network.</summary>
    private static X509ChainPolicy TrustingTheRootAlone() => new()
    {
        TrustMode = X509ChainTrustMode.CustomRootTrust,
        CustomTrustStore = { Root.Certificate },
        DisableCertificateDownloads = true,
        RevocationMode = X509RevocationMode.NoCheck,
    };

    /// <summary>A TLS handshake as a client that trusts <see cref="Root"/> alone, which reports what the server
    /// sent.</summary>
    private static async Task<Handshake> HandshakeAsync(int port, SslProtocols protocols = SslProtocols.Tls13,
        List<SslApplicationProtocol>? applications = null)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port).WaitAsync(Wait).ConfigureAwait(false);
        await using var ssl = new SslStream(tcp.GetStream());
        X509Certificate2? leaf = null;
        List<X509Certificate2> sent = [];
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "atr.localhost",
            EnabledSslProtocols = protocols,
            ApplicationProtocols = applications,
            CertificateChainPolicy = TrustingTheRootAlone(),
            RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
            {
                leaf = X509CertificateLoader.LoadCertificate(certificate!.GetRawCertData());
                sent = [.. chain!.ChainPolicy.ExtraStore.Select(item => X509CertificateLoader.LoadCertificate(item.RawData))];
                return errors == SslPolicyErrors.None;
            },
        }).WaitAsync(Wait).ConfigureAwait(false);
        return new Handshake(leaf!, sent, ssl.SslProtocol, ssl.NegotiatedApplicationProtocol);
    }

    /// <summary>Sends <paramref name="request"/> over TLS as written and returns everything the server answers
    /// until it closes the connection.</summary>
    private static async Task<string> RawAsync(int port, string request)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port).WaitAsync(Wait).ConfigureAwait(false);
        await using var ssl = new SslStream(tcp.GetStream());
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "atr.localhost",
            CertificateChainPolicy = TrustingTheRootAlone(),
        }).WaitAsync(Wait).ConfigureAwait(false);
        await ssl.WriteAsync(Encoding.ASCII.GetBytes(request)).ConfigureAwait(false);
        using var reader = new StreamReader(ssl, Encoding.ASCII);
        return await reader.ReadToEndAsync().WaitAsync(Wait).ConfigureAwait(false);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public async Task EveryListenerServesTheSelectedPairWithItsIntermediates(int sockets)
    {
        await using var listener = await StartAsync(sockets).ConfigureAwait(false);
        Assert.That(listener.Ports, Has.Count.EqualTo(Math.Max(sockets, 1)));
        foreach (var port in listener.Ports)
        {
            var handshake = await HandshakeAsync(port).ConfigureAwait(false);
            using var client = ClientFor(port);
            using var response = await client.GetAsync(new Uri("up", UriKind.Relative)).ConfigureAwait(false);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(handshake.Leaf.Thumbprint, Is.EqualTo(Leaf.Certificate.Thumbprint));
                // What the client received: the leaf, then the .cert's intermediate, and not the root.
                Assert.That(handshake.Sent.Select(item => item.Thumbprint),
                    Is.EqualTo(new[] { Leaf.Certificate.Thumbprint, Intermediate.Certificate.Thumbprint }));
                Assert.That(handshake.Protocol, Is.EqualTo(SslProtocols.Tls13));
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), "a client that trusts the root alone");
                Assert.That(await response.Content.ReadAsStringAsync().ConfigureAwait(false), Is.EqualTo("up"));
            }
        }
    }

    /// <summary>With sockets passed, the service listens on them alone and binds nothing of its own.</summary>
    [Test]
    public async Task PassedSocketsAreTheOnlyListeners()
    {
        await using var listener = await StartAsync(sockets: 2).ConfigureAwait(false);
        Assert.That(listener.App.Urls, Has.Count.EqualTo(2), string.Join(", ", listener.App.Urls));
    }

    /// <summary>TLS 1.2 is refused by the service's own pin: the control, a server of the same runtime and host
    /// policy that allows TLS 1.2, completes the same client's handshake.</summary>
    [Test]
    public async Task Tls12IsRefusedWhereTheHostAllowsIt()
    {
        await using var listener = await StartAsync().ConfigureAwait(false);
        await Assert.ThrowsAsync<AuthenticationException>(() => HandshakeAsync(listener.Ports[0], SslProtocols.Tls12))
            .ConfigureAwait(false);

        using var certificate = ServerCertificates.Load(Chain, new TlsHostPolicy(AtrLocalhost, "atr.localhost"),
            development: false, new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero));
        var control = new TcpListener(IPAddress.Loopback, 0);
        control.Start();
        try
        {
            var served = Task.Run(async () =>
            {
                using var accepted = await control.AcceptTcpClientAsync().WaitAsync(Wait).ConfigureAwait(false);
                await using var ssl = new SslStream(accepted.GetStream());
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificateContext = certificate.Context,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                }).ConfigureAwait(false);
            });
            var handshake = await HandshakeAsync(((IPEndPoint)control.LocalEndpoint).Port, SslProtocols.Tls12).ConfigureAwait(false);
            await served.ConfigureAwait(false);
            Assert.That(handshake.Protocol, Is.EqualTo(SslProtocols.Tls12));
        }
        finally
        {
            control.Stop();
        }
    }

    [Test]
    public async Task Http2IsNotOffered()
    {
        await using var listener = await StartAsync().ConfigureAwait(false);
        var handshake = await HandshakeAsync(listener.Ports[0],
            applications: [SslApplicationProtocol.Http2, SslApplicationProtocol.Http11]).ConfigureAwait(false);
        Assert.That(handshake.Application, Is.EqualTo(SslApplicationProtocol.Http11));
    }

    /// <summary>Kestrel's HTTP/1 takes HTTP/1.0, whose Host is optional: a request with one is served, and one
    /// without is refused by the host filter.</summary>
    [Test]
    public async Task Http10IsServedWithAHostAlone()
    {
        await using var listener = await StartAsync().ConfigureAwait(false);
        var withHost = await RawAsync(listener.Ports[0], "GET /up HTTP/1.0\r\nHost: atr.localhost\r\n\r\n").ConfigureAwait(false);
        var withoutHost = await RawAsync(listener.Ports[0], "GET /up HTTP/1.0\r\n\r\n").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(withHost, Does.Match(@"^HTTP/1\.[01] 200 "));
            Assert.That(withHost, Does.EndWith("up"));
            Assert.That(withoutHost, Does.Match(@"^HTTP/1\.[01] 400 "));
        }
    }

    /// <summary>A request in clear text fails the TLS handshake: no listener answers it, and none redirects it.</summary>
    [Test]
    public async Task AClearTextRequestGetsNoAnswer()
    {
        await using var listener = await StartAsync().ConfigureAwait(false);
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, listener.Ports[0]).ConfigureAwait(false);
        var stream = tcp.GetStream();
        await stream.WriteAsync("GET /up HTTP/1.1\r\nHost: atr.localhost\r\n\r\n"u8.ToArray()).ConfigureAwait(false);
        var received = new MemoryStream();
        try
        {
            await stream.CopyToAsync(received).WaitAsync(Wait).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // A reset is a refusal too.
        }

        Assert.That(Encoding.ASCII.GetString(received.ToArray()), Does.Not.Contain("HTTP/"));
    }

    /// <summary>The sign-in reads at most 1024 bytes; Kestrel answers a longer body with a 413 before the key is
    /// looked at, and a body within the limit reaches the endpoint.</summary>
    [Test]
    public async Task TheSignInRefusesABodyOver1024Bytes()
    {
        await using var listener = await StartAsync().ConfigureAwait(false);
        var port = listener.Ports[0];
        using var client = ClientFor(port);
        async Task<HttpStatusCode> SignInAsync(int length)
        {
            var body = $"{{\"apiKey\":\"{new string('a', length - 13)}\"}}";
            Assert.That(body, Has.Length.EqualTo(length));
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("api/session", UriKind.Relative))
            {
                Content = new StringContent(body, Encoding.ASCII, "application/json"),
            };
            request.Headers.Add("Origin", $"https://atr.localhost:{port}");
            using var response = await client.SendAsync(request).ConfigureAwait(false);
            return response.StatusCode;
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await SignInAsync(1024).ConfigureAwait(false), Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await SignInAsync(1025).ConfigureAwait(false), Is.EqualTo(HttpStatusCode.RequestEntityTooLarge));
        }
    }

    /// <summary>A start whose selected pair fails a check does not listen.</summary>
    [Test]
    public async Task KestrelDoesNotStartWithARefusedPair()
    {
        var files = TestPki.Files("50-operator", Leaf, [Intermediate], Root);
        files["50-operator.key"] = Intermediate.KeyPem;
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(tls: TestPki.TlsFilesOf(files)))
            .ConfigureAwait(false);
        Assert.That(thrown!.Message, Does.Contain("50-operator.key is not the key of the leaf"));
    }
}

/// <summary>What the start logs about the certificate: the file, the subject, the algorithm, the fingerprint and the
/// end, with a warning under 30 days to the chain's end. Never the key.</summary>
[TestFixture]
public sealed class CertificateStartLogTests
{
    [TestCase(400, false)]
    [TestCase(10, true)]
    public async Task TheStartNamesThePairAndWarnsBeforeItsEnd(int daysLeft, bool warns)
    {
        var logger = new CapturingLogger<Tls.CertificateAtStart>();
        var time = new FakeTimeProvider(TestPki.Until.AddDays(-daysLeft));
        await using var app = TestHost.Build("Production", configure: builder =>
        {
            builder.Services.AddSingleton<TimeProvider>(time);
            builder.Services.AddSingleton<ILogger<Tls.CertificateAtStart>>(logger);
        });
        await app.StartAsync().ConfigureAwait(false);
        await app.StopAsync().ConfigureAwait(false);
        var fingerprint = string.Join(':', Convert.ToHexString(TestCredentials.TlsLeaf.Certificate.GetCertHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256)).Chunk(2).Select(pair => new string(pair)));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(logger.Lines.Single(line => line.Level == LogLevel.Information).Text,
                Does.Contain("Presenting the TLS certificate 0-self-signed.cert").And.Contain(fingerprint).And.Contain("ECDSA P-256"));
            Assert.That(logger.Lines.Any(line => line.Level == LogLevel.Warning && line.Text.Contains($"has {daysLeft} days left",
                StringComparison.Ordinal)), Is.EqualTo(warns));
            Assert.That(logger.Lines.Select(line => line.Text), Has.None.Contains("PRIVATE KEY"));
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Text)> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add((logLevel, formatter(state, exception)));
    }
}
