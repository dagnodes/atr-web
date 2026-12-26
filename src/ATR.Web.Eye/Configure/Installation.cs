using ATR.Web.Platform.Configure;

namespace ATR.Web.Eye.Configure;

/// <summary>What the platform's start-up messages say of ATR Web Eye as <c>packaging/install.sh</c> installs it: its
/// units and its certificate directory.</summary>
internal static class Installation
{
    public static readonly PlatformTexts Texts = new()
    {
        MissingCredentialsDirectory = "atr-web-eye.service passes api-keys and session-key with LoadCredential=; "
            + "a development run sets the variable to a directory that holds those files.",
        MissingCertificate = "atr-web-eye.service loads /etc/atr-web/eye/ws-certs.d with LoadCredential=tls:, where "
            + "install.sh or atr-web-certificate.sh generate puts the generated pair.",
        UnsupportedKestrelEndpoints = "The installed service takes another address as a ListenStream line in "
            + "a drop-in of atr-web-eye.socket.",
    };
}
