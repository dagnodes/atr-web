using ATR.WebUI.ServiceInterface.Records;

namespace ATR.WebUI.Configure;

internal static class Snapshots
{
    /// <summary>Binds <c>Snapshots</c> and refuses to start without an absolute <c>Root</c>.</summary>
    public static WebApplicationBuilder AddSnapshots(this WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<SnapshotsOptions>()
            .BindConfiguration(SnapshotsOptions.Section)
            .ValidateDataAnnotations()
            .Validate(options => Path.IsPathFullyQualified(options.Root), "Snapshots:Root must be an absolute path.")
            .ValidateOnStart();
        builder.Services.AddSingleton<SnapshotReader>();
        return builder;
    }
}
