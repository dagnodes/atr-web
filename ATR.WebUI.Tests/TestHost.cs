using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;

namespace ATR.WebUI.Tests;

/// <summary>The application's pipeline from <c>Program.Build</c> on a test server, with probe endpoints mapped where
/// the application's own endpoints go. <c>configure</c> runs before <c>Program.Build</c>, so a service a test
/// registers there replaces one the application only adds when absent, such as the <c>TimeProvider</c>.</summary>
internal sealed class TestHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    private TestHost(WebApplication app)
    {
        _app = app;
        Client = app.GetTestClient();
    }

    public HttpClient Client { get; }

    /// <summary>The test server itself, for a request an <see cref="HttpClient"/> cannot express, such as one
    /// without a <c>Host</c> header.</summary>
    public TestServer Server => _app.GetTestServer();

    public static WebApplication Build(string environment, Action<WebApplication>? mapEndpoints = null,
        Action<WebApplicationBuilder>? configure = null, string? webRoot = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environment,
            WebRootPath = webRoot,
        });
        builder.WebHost.UseTestServer();
        builder.Configuration["Snapshots:Root"] = RepositoryPaths.Fixture("clean");
        configure?.Invoke(builder);
        return Program.Build(builder, mapEndpoints);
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
        await _app.DisposeAsync().ConfigureAwait(false);
    }
}
