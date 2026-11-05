using ATR.WebUI.ServiceInterface.Records;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ATR.WebUI.Configure;

internal static class Snapshots
{
    /// <summary>Binds <c>Snapshots</c> and refuses to start without an absolute <c>Root</c> and a positive
    /// <c>StaleAfter</c>. Registers the system clock unless a test registered its own first, and the cursor signer,
    /// whose key lives as long as the process.</summary>
    public static WebApplicationBuilder AddSnapshots(this WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<SnapshotsOptions>()
            .BindConfiguration(SnapshotsOptions.Section)
            .ValidateDataAnnotations()
            .Validate(options => Path.IsPathFullyQualified(options.Root), "Snapshots:Root must be an absolute path.")
            .Validate(options => options.StaleAfter > TimeSpan.Zero, "Snapshots:StaleAfter must be positive.")
            .ValidateOnStart();
        builder.Services.AddSingleton<SnapshotReader>();
        builder.Services.AddSingleton<CursorSigner>();
        builder.Services.TryAddSingleton(TimeProvider.System);
        return builder;
    }
}
