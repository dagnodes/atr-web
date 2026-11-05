using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;

namespace ATR.WebUI.Tests;

/// <summary>The application's pipeline from <c>Program.Build</c> on a test server, with probe endpoints mapped where
/// the application's own endpoints go.</summary>
internal sealed class TestHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    private TestHost(WebApplication app)
    {
        _app = app;
        Client = app.GetTestClient();
    }

    public HttpClient Client { get; }

    public static WebApplication Build(string environment, Action<WebApplication> mapEndpoints)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        builder.Configuration["Snapshots:Root"] = RepositoryPaths.Fixture("clean");
        return Program.Build(builder, mapEndpoints);
    }

    public static async Task<TestHost> StartAsync(string environment, Action<WebApplication> mapEndpoints)
    {
        var app = Build(environment, mapEndpoints);
        await app.StartAsync().ConfigureAwait(false);
        return new TestHost(app);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync().ConfigureAwait(false);
    }
}
