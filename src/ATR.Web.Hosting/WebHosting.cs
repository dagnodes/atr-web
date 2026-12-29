using ATR.Web.Platform.Configure;
using Microsoft.AspNetCore.Builder;

namespace ATR.Web.Hosting;

public static class WebHosting
{
    /// <summary>
    /// Registers what every application of ATR Web is served with: the access gate and its credentials, the limit on
    /// the requests answered at one time, the check of <c>Host</c>, the certificate and the listener, each as the
    /// platform registers it. A start-up message of those ends with the sentence for <paramref name="installation"/>,
    /// so the operator reads the units and the directory of the application that did not start.
    /// <paramref name="maxFileBytes"/> is the most the application reads of one file for a request, which the start's
    /// line states.
    /// </summary>
    public static WebApplicationBuilder AddWebHosting(this WebApplicationBuilder builder, WebInstallation installation,
        int maxFileBytes)
    {
        ArgumentNullException.ThrowIfNull(installation);
        builder.AddAccess(InstallationDiagnostics.MissingCredentialsDirectory(installation));
        builder.AddConcurrencyLimit(maxFileBytes);
        builder.AddHostCheck();
        builder.AddTls(InstallationDiagnostics.MissingCertificate(installation));
        builder.AddListen(InstallationDiagnostics.UnsupportedKestrelEndpoints(installation));
        return builder;
    }
}
