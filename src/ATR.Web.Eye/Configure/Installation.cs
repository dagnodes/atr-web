using ATR.Web.Hosting;

namespace ATR.Web.Eye.Configure;

/// <summary>ATR Web Eye as <c>packaging/install.sh</c> installs it.</summary>
internal static class Installation
{
    public static readonly WebInstallation Eye = new()
    {
        ServiceUnit = "atr-web-eye.service",
        SocketUnit = "atr-web-eye.socket",
        CertificateDirectory = "/etc/atr-web/eye/ws-certs.d",
        LogFileName = "atr-web-eye",
    };
}
