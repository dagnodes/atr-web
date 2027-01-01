using System.Text.Json;
using ATR.Web.Eye;
using ATR.Web.Platform.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ATR.Web.Tests;

/// <summary>The application's pipeline from <c>Program.Build</c> on a test server at <c>https://atr-eye.localhost/</c>, the
/// service's shipped name, with probe endpoints mapped where the application's own endpoints go. <c>configure</c>
/// runs before <c>Program.Build</c>, so a service a test registers there replaces one the application only adds when
/// absent, such as the <c>TimeProvider</c> or the <c>TlsFiles</c>. The host reads the credentials of
/// <see cref="TestCredentials"/> and presents its TLS pair, and <see cref="Client"/> sends their API key. It has no
/// memory limit, so the count of requests answered at one time does not depend on what runs the tests.</summary>
internal sealed class TestHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    private TestHost(WebApplication app)
    {
        _app = app;
        Client = app.GetTestClient();
        Client.DefaultRequestHeaders.Add("X-Api-Key", TestCredentials.ApiKey);
        Anonymous = app.GetTestClient();
    }

    /// <summary>Sends the test API key on every request.</summary>
    public HttpClient Client { get; }

    /// <summary>Sends no credential, and no cookie a response set: a test adds the header it is about.</summary>
    public HttpClient Anonymous { get; }

    /// <summary>The test server itself, for a request an <see cref="HttpClient"/> cannot express, such as one
    /// without a <c>Host</c> header.</summary>
    public TestServer Server => _app.GetTestServer();

    /// <summary>The address every request of <see cref="Client"/> and <see cref="Anonymous"/> goes to.</summary>
    public static readonly Uri BaseAddress = new("https://atr-eye.localhost/");

    /// <summary>The <c>Origin</c> a page of the service sends.</summary>
    public const string Origin = "https://atr-eye.localhost";

    public static WebApplication Build(string environment, Action<WebApplication>? mapEndpoints = null,
        Action<WebApplicationBuilder>? configure = null, string? webRoot = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environment,
            WebRootPath = webRoot,
        });
        builder.WebHost.UseTestServer(options => options.BaseAddress = BaseAddress);
        builder.Configuration["Snapshots:Root"] = RepositoryPaths.Fixture("clean");
        builder.Configuration["CREDENTIALS_DIRECTORY"] = TestCredentials.Directory;
        builder.Services.AddSingleton(TestCredentials.Tls);
        builder.Services.AddSingleton(MemoryLimit.None);
        configure?.Invoke(builder);
        return Program.Build(builder, mapEndpoints);
    }

    /// <summary>The JSON options the application writes and reads its envelopes with.</summary>
    public static async Task<JsonSerializerOptions> SerializerOptionsAsync()
    {
        var app = Build("Production");
        await using (app.ConfigureAwait(false))
        {
            return app.Services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
        }
    }

    public static async Task<TestHost> StartAsync(string environment, Action<WebApplication>? mapEndpoints = null,
        Action<WebApplicationBuilder>? configure = null, string? webRoot = null)
    {
        var app = Build(environment, mapEndpoints, configure, webRoot);
        await app.StartAsync().ConfigureAwait(false);
        return new TestHost(app);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        Anonymous.Dispose();
        await _app.DisposeAsync().ConfigureAwait(false);
    }
}
