namespace ATR.Web.Hosting;

/// <summary>What <c>packaging/install.sh</c> names for one application: the units that run it and the directory
/// its certificates are in. An application states its own, and the hosting's messages name them.</summary>
public sealed record WebInstallation
{
    /// <summary>The unit that runs the backend and passes its credentials, such as <c>app.service</c>.</summary>
    public required string ServiceUnit { get; init; }

    /// <summary>The unit that holds the listener's addresses, such as <c>app.socket</c>.</summary>
    public required string SocketUnit { get; init; }

    /// <summary>The absolute path of the directory the service unit loads as the credential <c>tls</c>.</summary>
    public required string CertificateDirectory { get; init; }
}
