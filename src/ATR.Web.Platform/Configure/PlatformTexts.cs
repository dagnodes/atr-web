namespace ATR.Web.Platform.Configure;

/// <summary>
/// The sentences of the platform's start-up messages that name a host's installation: its units, its directories and
/// the programs that fill them. The platform states what is missing and does not name an application, so the host
/// that composes it gives the sentence that follows, which tells the operator where the missing thing comes from.
/// </summary>
public sealed record PlatformTexts
{
    /// <summary>After "CREDENTIALS_DIRECTORY is not set:": what sets the variable for the installed service and for
    /// a development run.</summary>
    public required string MissingCredentialsDirectory { get; init; }

    /// <summary>After "CREDENTIALS_DIRECTORY holds no tls_ file.": what passes the TLS files and what writes
    /// them.</summary>
    public required string MissingCertificate { get; init; }

    /// <summary>After "Kestrel:Endpoints is not supported: set Listen:Url.": how the installed service is given
    /// another address.</summary>
    public required string UnsupportedKestrelEndpoints { get; init; }
}
