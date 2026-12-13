using System.Formats.Asn1;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace ATR.WebUI.ServiceInterface.Access;

/// <summary>The names the service answers under: <c>AllowedHosts</c> and <c>Session:Host</c>, which the start compares
/// with the certificate's names.</summary>
public sealed record TlsDeployment(IReadOnlyList<string> AllowedHosts, string SessionHost);

/// <summary>The pair the selection chose: the <c>.cert</c>, the <c>.key</c> of the same base name, and the
/// <c>-ca.pem</c> of that base name, which may be absent. Names are the files' own, without <c>tls_</c>.</summary>
public sealed record TlsSelection(string Certificate, string Key, string Root);

/// <summary>
/// The certificate the service presents, loaded and checked at start. <see cref="Context"/> holds the leaf and the
/// intermediates of its <c>.cert</c>, which every handshake sends: a client that trusts the root alone needs them.
/// </summary>
public sealed class ServerCertificate : IDisposable
{
    internal ServerCertificate(string source, X509Certificate2 leaf, X509Certificate2Collection intermediates,
        X509Certificate2? root, string algorithm)
    {
        Source = source;
        Leaf = leaf;
        Intermediates = intermediates;
        Root = root;
        Algorithm = algorithm;
        // Offline: the unit has no network, and a chain completed from elsewhere would not be the chain the .cert
        // states. Kestrel's own ServerCertificateChain builds this context without the flag (10.0.16).
        Context = SslStreamCertificateContext.Create(leaf, intermediates, offline: true);
    }

    /// <summary>The selected <c>.cert</c>, or what the Development fallback drew.</summary>
    public string Source { get; }

    /// <summary>The leaf, with its private key.</summary>
    public X509Certificate2 Leaf { get; }

    public X509Certificate2Collection Intermediates { get; }

    /// <summary>The pair's <c>-ca.pem</c>, under which the chain verified; absent for an operator's pair without one.</summary>
    public X509Certificate2? Root { get; }

    /// <summary>The leaf's key, as a person reads it: <c>ECDSA P-384</c>, <c>RSA 3072</c>, <c>ML-DSA-65</c>.</summary>
    public string Algorithm { get; }

    public SslStreamCertificateContext Context { get; }

    /// <summary>The leaf's SHA-256 fingerprint in openssl's form, which atr-webui-certificate.sh prints too.</summary>
    public string Fingerprint => ServerCertificates.FingerprintOf(Leaf);

    public DateTimeOffset NotAfter => new DateTimeOffset(Leaf.NotAfter).ToUniversalTime();

    public void Dispose()
    {
        Leaf.Dispose();
        foreach (var certificate in Intermediates)
        {
            certificate.Dispose();
        }

        Root?.Dispose();
    }
}

/// <summary>
/// The certificate directory in the form <c>packaging/atr-webui-certificate.sh</c> writes and checks, read from the
/// credentials systemd passes: <c>LoadCredential=tls:/etc/atr-webui/ws-certs.d</c> gives each file of the directory
/// as <c>tls_&lt;file name&gt;</c>. A file counts when its name is <c>&lt;base&gt;.cert</c>, <c>&lt;base&gt;.key</c>
/// or <c>&lt;base&gt;-ca.pem</c>, the base matching <c>[A-Za-z0-9][A-Za-z0-9._-]{0,63}</c>. The service presents the
/// <c>.cert</c> whose complete file name is last in byte order, with the <c>.key</c> of its base name, as cockpit-tls
/// does, and refuses to start when that pair fails a check: it does not fall back to an earlier pair.
/// </summary>
public static partial class ServerCertificates
{
    public const string CredentialPrefix = "tls_";

    /// <summary>The base name of the set the installer generates, which needs its <c>-ca.pem</c>.</summary>
    public const string GeneratedBase = "0-self-signed";

    /// <summary>Under this many days left, the start logs a warning.</summary>
    public const int WarningDays = 30;

    private const string ServerAuth = "1.3.6.1.5.5.7.3.1";

    private static readonly Encoding StrictAscii =
        Encoding.GetEncoding("us-ascii", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    private static readonly Dictionary<string, string> Curves = new(StringComparer.Ordinal)
    {
        ["1.2.840.10045.3.1.7"] = "P-256",
        ["1.3.132.0.34"] = "P-384",
        ["1.3.132.0.35"] = "P-521",
    };

    // The signature on the leaf, which is its issuer's algorithm: ECDSA or RSA PKCS #1 v1.5 with SHA-256 or
    // stronger, or ML-DSA. RSASSA-PSS states its hash in its parameters and is read apart.
    private static readonly HashSet<string> Signatures = new(StringComparer.Ordinal)
    {
        "1.2.840.10045.4.3.2", "1.2.840.10045.4.3.3", "1.2.840.10045.4.3.4",
        "1.2.840.113549.1.1.11", "1.2.840.113549.1.1.12", "1.2.840.113549.1.1.13",
        "2.16.840.1.101.3.4.3.17", "2.16.840.1.101.3.4.3.18", "2.16.840.1.101.3.4.3.19",
    };

    private const string RsassaPss = "1.2.840.113549.1.1.10";

    private static readonly HashSet<string> PssHashes = new(StringComparer.Ordinal)
    {
        "2.16.840.1.101.3.4.2.1", "2.16.840.1.101.3.4.2.2", "2.16.840.1.101.3.4.2.3",
    };

    // The chain statuses of a .cert without a -ca.pem that only say its top was not checked against a root.
    private const X509ChainStatusFlags Untrusted = X509ChainStatusFlags.PartialChain | X509ChainStatusFlags.UntrustedRoot;

    [GeneratedRegex(@"^(?<base>[A-Za-z0-9][A-Za-z0-9._-]{0,63})(?<suffix>\.cert|\.key|-ca\.pem)\z", RegexOptions.CultureInvariant)]
    private static partial Regex FileName();

    /// <summary>
    /// Returns the pair to present among <paramref name="fileNames"/> (regular files, without <c>tls_</c>): the
    /// <c>.cert</c> whose complete file name is last in byte order. Null when none counts.
    /// </summary>
    public static TlsSelection? Select(IEnumerable<string> fileNames)
    {
        ArgumentNullException.ThrowIfNull(fileNames);
        string? selected = null;
        foreach (var name in fileNames)
        {
            var match = FileName().Match(name);
            if (match.Success && match.Groups["suffix"].Value == ".cert"
                && (selected is null || string.CompareOrdinal(name, selected) > 0))
            {
                selected = name;
            }
        }

        if (selected is null)
        {
            return null;
        }

        var name0 = selected[..^".cert".Length];
        return new TlsSelection(selected, name0 + ".key", name0 + "-ca.pem");
    }

    /// <summary>
    /// Loads the selected pair through <paramref name="read"/> (a file's bytes by name, or null when it is absent) and
    /// runs the start checks on it. Throws <see cref="InvalidOperationException"/>, whose message names the file and
    /// the check, when one fails.
    /// </summary>
    public static ServerCertificate Load(TlsSelection selection, Func<string, byte[]?> read, TlsDeployment deployment,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(deployment);
        var certificates = ReadCertificates(read(selection.Certificate)
            ?? throw Refused(selection.Certificate, "could not be read"), selection.Certificate);
        var keyText = ReadKey(read(selection.Key)
            ?? throw Refused(selection.Certificate,
                $"has no key: {selection.Key} is missing, and a certificate is not presented without its key"),
            selection.Key);
        var rootBytes = read(selection.Root);
        if (rootBytes is null && selection.Certificate == GeneratedBase + ".cert")
        {
            throw Refused(selection.Certificate, $"is the generated pair, which is checked under its root, and {selection.Root} is missing");
        }

        X509Certificate2 leaf;
        try
        {
            leaf = X509Certificate2.CreateFromPem(PemEncoding.WriteString("CERTIFICATE", certificates[0].RawData), keyText);
        }
        catch (CryptographicException exception)
        {
            throw Refused(selection.Key, $"is not the key of the leaf in {selection.Certificate} ({exception.Message})");
        }

        var intermediates = new X509Certificate2Collection();
        intermediates.AddRange(certificates.Skip(1).ToArray());
        certificates[0].Dispose();
        X509Certificate2? root = null;
        try
        {
            if (rootBytes is not null)
            {
                var roots = ReadCertificates(rootBytes, selection.Root);
                if (roots.Count != 1)
                {
                    throw Refused(selection.Root, $"holds {roots.Count} certificates; it holds the one root the chain ends in");
                }

                root = roots[0];
            }

            var algorithm = CheckLeaf(leaf, selection.Certificate);
            CheckDates(leaf, intermediates, selection.Certificate, now);
            CheckChain(leaf, intermediates, root, selection, now);
            CheckDeployment(leaf, deployment, selection.Certificate);
            return new ServerCertificate(selection.Certificate, leaf, intermediates, root, algorithm);
        }
        catch
        {
            leaf.Dispose();
            root?.Dispose();
            foreach (var certificate in intermediates)
            {
                certificate.Dispose();
            }

            throw;
        }
    }

    /// <summary>
    /// The Development fallback where no TLS file was passed at all: a self-signed ECDSA P-384 leaf for
    /// <see cref="TlsDeployment.SessionHost"/>, drawn in memory, which no client can verify and which changes on every
    /// start. The names it holds are checked as a file's are.
    /// </summary>
    public static ServerCertificate CreateEphemeral(TlsDeployment deployment, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var request = new CertificateRequest(new X500DistinguishedName("CN=" + deployment.SessionHost), key,
            HashAlgorithmName.SHA384);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(deployment.SessionHost);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ServerAuth)], false));
        var leaf = request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(30));
        try
        {
            const string source = "a self-signed certificate drawn at start";
            CheckDeployment(leaf, deployment, source);
            return new ServerCertificate(source, leaf, [], null, "ECDSA P-384");
        }
        catch
        {
            leaf.Dispose();
            throw;
        }
    }

    internal static string FingerprintOf(X509Certificate2 certificate) =>
        string.Join(':', Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256)).Chunk(2)
            .Select(pair => new string(pair)));

    /// <summary>The certificates of a <c>.cert</c> or a <c>-ca.pem</c>: PEM certificate blocks and white space alone,
    /// at least one. A private key or any other block is refused.</summary>
    private static List<X509Certificate2> ReadCertificates(byte[] bytes, string file)
    {
        var certificates = new List<X509Certificate2>();
        try
        {
            foreach (var (label, data) in ReadPem(bytes, file))
            {
                if (label != "CERTIFICATE")
                {
                    throw Refused(file, $"holds a {label} block; it holds certificates alone");
                }

                try
                {
                    certificates.Add(X509CertificateLoader.LoadCertificate(data));
                }
                catch (CryptographicException exception)
                {
                    throw Refused(file, $"holds a certificate that cannot be read ({exception.Message})");
                }
            }
        }
        catch
        {
            foreach (var certificate in certificates)
            {
                certificate.Dispose();
            }

            throw;
        }

        return certificates.Count > 0 ? certificates : throw Refused(file, "holds no certificate");
    }

    /// <summary>The <c>.key</c>: one private key in PEM, not encrypted, since the service starts unattended.</summary>
    private static string ReadKey(byte[] bytes, string file)
    {
        var blocks = ReadPem(bytes, file);
        return blocks is [(var label, _)] && label is "PRIVATE KEY" or "EC PRIVATE KEY" or "RSA PRIVATE KEY"
            ? StrictAscii.GetString(bytes)
            : throw Refused(file, "is not one private key in PEM without encryption");
    }

    /// <summary>The PEM blocks of a file with nothing but white space around them; text outside a block is refused.</summary>
    private static List<(string Label, byte[] Data)> ReadPem(byte[] bytes, string file)
    {
        string text;
        try
        {
            text = StrictAscii.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw Refused(file, "is not PEM: it holds a byte outside ASCII");
        }

        var blocks = new List<(string, byte[])>();
        var rest = text.AsSpan();
        while (PemEncoding.TryFind(rest, out var fields))
        {
            if (!rest[..fields.Location.Start].IsWhiteSpace())
            {
                throw Refused(file, "is not PEM: it holds text outside a block");
            }

            blocks.Add((rest[fields.Label].ToString(), Convert.FromBase64String(rest[fields.Base64Data].ToString())));
            rest = rest[fields.Location.End..];
        }

        return rest.IsWhiteSpace() ? blocks : throw Refused(file, "is not PEM: it holds text outside a block");
    }

    /// <summary>The leaf is not a CA, may serve TLS, and has a key and a signature the service takes. Returns the key's
    /// name.</summary>
    private static string CheckLeaf(X509Certificate2 leaf, string file)
    {
        if (leaf.Extensions.OfType<X509BasicConstraintsExtension>().FirstOrDefault() is { CertificateAuthority: true })
        {
            throw Refused(file, "holds a leaf that is a CA certificate; a server presents a certificate that is not a CA");
        }

        if (leaf.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault() is { } usages
            && !usages.EnhancedKeyUsages.Cast<Oid>().Any(usage => usage.Value == ServerAuth))
        {
            throw Refused(file, "holds a leaf whose extended key usage lacks serverAuth");
        }

        if (leaf.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault() is { } keyUsage
            && !keyUsage.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature))
        {
            throw Refused(file, "holds a leaf whose key usage lacks digitalSignature");
        }

        var signature = leaf.SignatureAlgorithm.Value ?? "";
        if (!Signatures.Contains(signature) && !(signature == RsassaPss && PssHashes.Contains(PssHash(leaf))))
        {
            throw Refused(file, $"holds a leaf signed with {Describe(leaf.SignatureAlgorithm)}"
                + (signature == RsassaPss ? $" and the hash {PssHash(leaf)}" : "")
                + "; the service takes ECDSA or RSA with SHA-256 or stronger, or ML-DSA");
        }

        return KeyOf(leaf) ?? throw Refused(file, $"holds a leaf whose key is {DescribeKey(leaf)}; the service takes "
            + "ECDSA on P-256, P-384 or P-521, RSA of 3072 bits or more, ML-DSA-65 or ML-DSA-87");
    }

    private static string? KeyOf(X509Certificate2 leaf)
    {
        switch (leaf.PublicKey.Oid.Value)
        {
            case "1.2.840.10045.2.1":
                using (var key = leaf.GetECDsaPublicKey())
                {
                    var curve = key?.ExportParameters(false).Curve;
                    return curve?.IsNamed == true && curve.Value.Oid.Value is { } oid && Curves.TryGetValue(oid, out var name)
                        ? "ECDSA " + name
                        : null;
                }

            case "1.2.840.113549.1.1.1":
                using (var key = leaf.GetRSAPublicKey())
                {
                    return key?.KeySize >= 3072 ? "RSA " + key.KeySize : null;
                }

            case "2.16.840.1.101.3.4.3.18":
                return "ML-DSA-65";
            case "2.16.840.1.101.3.4.3.19":
                return "ML-DSA-87";
            default:
                return null;
        }
    }

    private static string DescribeKey(X509Certificate2 leaf)
    {
        switch (leaf.PublicKey.Oid.Value)
        {
            case "1.2.840.10045.2.1":
                using (var key = leaf.GetECDsaPublicKey())
                {
                    var curve = key?.ExportParameters(false).Curve;
                    return "ECDSA on " + (curve?.IsNamed == true ? Describe(curve.Value.Oid) : "an unnamed curve");
                }

            case "1.2.840.113549.1.1.1":
                using (var key = leaf.GetRSAPublicKey())
                {
                    return $"RSA of {key?.KeySize} bits";
                }

            default:
                return Describe(leaf.PublicKey.Oid);
        }
    }

    private static string Describe(Oid oid) => oid.FriendlyName is { Length: > 0 } name ? $"{name} ({oid.Value})" : oid.Value ?? "?";

    /// <summary>The hash algorithm an RSASSA-PSS signature names in its parameters; SHA-1 when they do not name one,
    /// as RFC 4055 sets the default.</summary>
    private static string PssHash(X509Certificate2 certificate)
    {
        const string sha1 = "1.3.14.3.2.26";
        try
        {
            var outer = new AsnReader(certificate.RawData, AsnEncodingRules.DER).ReadSequence();
            outer.ReadEncodedValue();
            var algorithm = outer.ReadSequence();
            algorithm.ReadObjectIdentifier();
            if (!algorithm.HasData)
            {
                return sha1;
            }

            var parameters = algorithm.ReadSequence();
            var hashTag = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
            return parameters.HasData && parameters.PeekTag().HasSameClassAndValue(hashTag)
                ? parameters.ReadSequence(hashTag).ReadSequence().ReadObjectIdentifier()
                : sha1;
        }
        catch (AsnContentException)
        {
            return "unreadable";
        }
    }

    /// <summary>The leaf and every intermediate are valid at <paramref name="now"/>.</summary>
    private static void CheckDates(X509Certificate2 leaf, X509Certificate2Collection intermediates, string file,
        DateTimeOffset now)
    {
        var position = 0;
        foreach (var certificate in new[] { leaf }.Concat(intermediates.Cast<X509Certificate2>()))
        {
            var notBefore = new DateTimeOffset(certificate.NotBefore).ToUniversalTime();
            var notAfter = new DateTimeOffset(certificate.NotAfter).ToUniversalTime();
            if (now < notBefore)
            {
                throw Refused(file, $"certificate {position} is valid from {notBefore:yyyy-MM-ddTHH:mm:ssZ} only");
            }

            if (now > notAfter)
            {
                throw Refused(file, $"certificate {position} expired at {notAfter:yyyy-MM-ddTHH:mm:ssZ}");
            }

            position++;
        }
    }

    /// <summary>
    /// Each certificate of the <c>.cert</c> is issued by the next, and the chain verifies under the pair's
    /// <c>-ca.pem</c>, with that root as its one trust anchor, where there is one. The chain is built offline at
    /// <paramref name="now"/>; the certificates of the file are its first elements, in order. A critical extension
    /// the runtime does not know, a signature that does not verify, or a usage outside a TLS server fails it.
    /// </summary>
    private static void CheckChain(X509Certificate2 leaf, X509Certificate2Collection intermediates, X509Certificate2? root,
        TlsSelection selection, DateTimeOffset now)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.VerificationTime = now.UtcDateTime;
        chain.ChainPolicy.VerificationTimeIgnored = false;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid(ServerAuth));
        chain.ChainPolicy.ExtraStore.AddRange(intermediates);
        // Without a -ca.pem nothing is trusted, the system's roots included: the file's own links are checked.
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        if (root is not null)
        {
            chain.ChainPolicy.CustomTrustStore.Add(root);
        }

        var built = chain.Build(leaf);
        var elements = chain.ChainElements;
        try
        {
            var fileCertificates = new[] { leaf }.Concat(intermediates.Cast<X509Certificate2>()).ToList();
            for (var position = 1; position < fileCertificates.Count; position++)
            {
                if (elements.Count <= position || !elements[position].Certificate.RawData.AsSpan()
                        .SequenceEqual(fileCertificates[position].RawData))
                {
                    throw Refused(selection.Certificate,
                        $"certificate {position} is not the issuer of certificate {position - 1}; a .cert holds the leaf, then its intermediates, each issued by the next");
                }
            }

            var problems = chain.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (all, status) => all | status.Status);
            if (root is not null)
            {
                if (!built || !elements[^1].Certificate.RawData.AsSpan().SequenceEqual(root.RawData))
                {
                    throw Refused(selection.Certificate, $"does not verify under {selection.Root}: {Statuses(chain)}");
                }
            }
            else if ((problems & ~Untrusted) != X509ChainStatusFlags.NoError)
            {
                throw Refused(selection.Certificate, $"does not verify: {Statuses(chain)}");
            }
        }
        finally
        {
            foreach (var element in elements)
            {
                element.Certificate.Dispose();
            }
        }
    }

    private static string Statuses(X509Chain chain) =>
        chain.ChainStatus.Length == 0
            ? "the chain ends elsewhere"
            : string.Join("; ", chain.ChainStatus.Select(status => $"{status.Status} ({status.StatusInformation.Trim()})"));

    /// <summary>
    /// <c>AllowedHosts</c> is not empty and holds no wildcard; each of its names is a DNS name of the certificate, or
    /// one of its IP addresses for an address literal; <c>Session:Host</c> is a DNS name among them. A name the
    /// certificate holds beyond those grants nothing.
    /// </summary>
    private static void CheckDeployment(X509Certificate2 leaf, TlsDeployment deployment, string source)
    {
        var alternativeNames = leaf.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        var dnsNames = alternativeNames?.EnumerateDnsNames().ToList() ?? [];
        var addresses = alternativeNames?.EnumerateIPAddresses().ToList() ?? [];
        if (deployment.AllowedHosts.Count == 0)
        {
            throw new InvalidOperationException("AllowedHosts is empty; it holds the names of the certificate clients use.");
        }

        foreach (var host in deployment.AllowedHosts)
        {
            if (host.Contains('*', StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"AllowedHosts holds {host}; it holds the certificate's names one by one, without a wildcard.");
            }

            var literal = host.StartsWith('[') && host.EndsWith(']') ? host[1..^1] : host;
            if (IPAddress.TryParse(literal, out var address) && Uri.CheckHostName(literal) is UriHostNameType.IPv4 or UriHostNameType.IPv6)
            {
                if (!addresses.Contains(address))
                {
                    throw new InvalidOperationException(
                        $"AllowedHosts holds {host}, which is not an IP address of {source} ({Listed(addresses.Select(item => item.ToString()))}).");
                }
            }
            else if (Uri.CheckHostName(host) == UriHostNameType.Dns)
            {
                if (!dnsNames.Contains(host, StringComparer.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"AllowedHosts holds {host}, which is not a DNS name of {source} ({Listed(dnsNames)}).");
                }
            }
            else
            {
                throw new InvalidOperationException($"AllowedHosts holds {host}, which is neither a host name nor an IP address.");
            }
        }

        if (Uri.CheckHostName(deployment.SessionHost) != UriHostNameType.Dns
            || !deployment.AllowedHosts.Contains(deployment.SessionHost, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Session:Host is {deployment.SessionHost}; it is a DNS name that AllowedHosts holds, so that the browser's session works under a name of the certificate.");
        }
    }

    private static string Listed(IEnumerable<string> names) =>
        names.ToList() is { Count: > 0 } list ? string.Join(", ", list) : "none";

    private static InvalidOperationException Refused(string file, string reason) =>
        new($"The TLS certificate is refused: {file} {reason}.");
}
