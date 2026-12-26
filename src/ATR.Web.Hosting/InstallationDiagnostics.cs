namespace ATR.Web.Hosting;

/// <summary>
/// The sentences that end the platform's start-up messages for one installation. The platform states what is
/// missing; each sentence here tells the operator where the missing thing comes from on a host installed with
/// systemd units, and names the application's own units and directory. A sentence cites no file of the checkout,
/// since the host that prints it has none.
/// </summary>
internal static class InstallationDiagnostics
{
    /// <summary>After "CREDENTIALS_DIRECTORY is not set:".</summary>
    public static string MissingCredentialsDirectory(WebInstallation installation) =>
        $"{installation.ServiceUnit} passes api-keys and session-key with LoadCredential=; a development run sets "
        + "the variable to a directory that holds those files.";

    /// <summary>After "CREDENTIALS_DIRECTORY holds no tls_ file.".</summary>
    public static string MissingCertificate(WebInstallation installation) =>
        $"{installation.ServiceUnit} loads {installation.CertificateDirectory} with LoadCredential=tls:, where "
        + "install.sh or atr-web-certificate.sh generate puts the generated pair.";

    /// <summary>After "Kestrel:Endpoints is not supported: set Listen:Url.".</summary>
    public static string UnsupportedKestrelEndpoints(WebInstallation installation) =>
        "The installed service takes another address as a ListenStream line in a drop-in of "
        + $"{installation.SocketUnit}.";
}
