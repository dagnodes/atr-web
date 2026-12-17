using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ATR.Web.Platform.Configure;

public static class Clock
{
    /// <summary>Registers the system clock unless a test registered its own first. The access gate, the certificate
    /// checks and a feature's endpoints read the time from it.</summary>
    public static WebApplicationBuilder AddClock(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);
        return builder;
    }
}
