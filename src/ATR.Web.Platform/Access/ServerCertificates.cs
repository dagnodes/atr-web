using System.Buffers;
using System.Formats.Asn1;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace ATR.Web.Platform.Access;

/// <summary>The names the service answers under: <c>AllowedHosts</c> and <c>Session:Host</c>, which the start compares
/// with the certificate's names.</summary>
public sealed record TlsHostPolicy(IReadOnlyList<string> AllowedHosts, string SessionHost);

/// <summary>The pair the selection chose, by file name without <c>tls_</c>: the <c>.cert</c>, the <c>.key</c> of the
/// same base name, and the <c>-ca.pem</c> of that base name, which may be absent.</summary>
public sealed record TlsSelection(string CertificateFile, string PrivateKeyFile, string RootCertificateFile);

/// <summary>
/// The TLS files among the credentials, by name without <c>tls_</c>. The names are listed once; a file is read when
/// the loader asks for it, so the key of a pair that is not selected is not read.
/// </summary>
public sealed class TlsFiles
{
    private readonly HashSet<string> _names;
    private readonly Func<string, byte[]> _read;

    /// <param name="names">The files there are.</param>
    /// <param name="read">Reads one of <paramref name="names"/>, into a new array on every call.</param>
    public TlsFiles(IEnumerable<string> names, Func<string, byte[]> read)
    {
        _names = new HashSet<string>(names, StringComparer.Ordinal);
        _read = read;
    }

    public IReadOnlyCollection<string> Names => _names;

    /// <summary>The bytes of <paramref name="name"/>, in an array the caller owns and may clear; null when the name is
    /// not among <see cref="Names"/>.</summary>
    public byte[]? Read(string name) => _names.Contains(name) ? _read(name) : null;
}

/// <summary>
/// The certificate the service presents, loaded and checked at start. <see cref="Context"/> holds the leaf and the
/// intermediates of its <c>.cert</c>, which every handshake sends: a client that trusts the root alone needs them.
/// </summary>
public sealed class ServerCertificate : IDisposable
{
    internal ServerCertificate(string source, X509Certificate2 leaf, X509Certificate2Collection intermediates,
        X509Certificate2? root, string algorithm, bool isEphemeral = false)
    {
        Source = source;
        IsEphemeral = isEphemeral;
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

    /// <summary>The Development fallback's certificate, drawn in memory at start, which no client can verify.</summary>
    public bool IsEphemeral { get; }

    /// <summary>The leaf, with its private key.</summary>
    public X509Certificate2 Leaf { get; }

    public X509Certificate2Collection Intermediates { get; }

    /// <summary>The pair's <c>-ca.pem</c>, under which the chain verified; absent for an operator's pair without one.</summary>
    public X509Certificate2? Root { get; }

    /// <summary>The leaf's key, as a person reads it: <c>ECDSA P-384</c>, <c>RSA 3072</c>, <c>ML-DSA-65</c>.</summary>
    public string Algorithm { get; }

    public SslStreamCertificateContext Context { get; }

    /// <summary>The leaf's SHA-256 fingerprint in openssl's form, which atr-web-certificate.sh prints too.</summary>
    public string Fingerprint => ServerCertificates.FingerprintOf(Leaf);

    /// <summary>The leaf's <c>notAfter</c>: the first second at which it is no longer valid, as OpenSSL counts it.</summary>
    public DateTimeOffset LeafNotAfter => ServerCertificates.NotAfterOf(Leaf);

    /// <summary>The earliest <c>notAfter</c> of the leaf, the intermediates and the root where there is one: a client
    /// that checks the whole chain refuses the service from then on.</summary>
    public DateTimeOffset EarliestChainExpiry =>
        new[] { Leaf }.Concat(Intermediates).Concat(Root is null ? [] : [Root]).Min(ServerCertificates.NotAfterOf);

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
/// The certificate directory in the form <c>packaging/atr-web-certificate.sh</c> writes and checks, read from the
/// credentials systemd passes: <c>LoadCredential=tls:&lt;certificate directory&gt;</c> gives each file of the directory
/// as <c>tls_&lt;file name&gt;</c>. A file counts when its name is <c>&lt;base&gt;.cert</c>, <c>&lt;base&gt;.key</c>
/// or <c>&lt;base&gt;-ca.pem</c>, the base matching <c>[A-Za-z0-9][A-Za-z0-9.-]{0,63}</c>. systemd loads the directory
/// recursively and names a file below it after its path, <c>/</c> turned into <c>_</c>, so a name with <c>_</c> never
/// counts: a pair in a subdirectory is never selected. The service presents the
/// <c>.cert</c> whose complete file name is last in byte order, with the <c>.key</c> of its base name, as cockpit-tls
/// does, and refuses to start when that pair fails a check: it does not fall back to an earlier pair.
/// </summary>
public static partial class ServerCertificates
{
    /// <summary>The base name of the set the installer generates, which needs its <c>-ca.pem</c>.</summary>
    public const string GeneratedBase = "0-self-signed";

    /// <summary>Under this many days left, the start logs a warning.</summary>
    public const int WarningDays = 30;

    private const string ServerAuth = "1.3.6.1.5.5.7.3.1";
    private const string EcPublicKey = "1.2.840.10045.2.1";
    private const string RsaEncryption = "1.2.840.113549.1.1.1";
    private const string RsassaPss = "1.2.840.113549.1.1.10";
    private const string MLDsa44 = "2.16.840.1.101.3.4.3.17";
    private const string MLDsa65 = "2.16.840.1.101.3.4.3.18";
    private const string MLDsa87 = "2.16.840.1.101.3.4.3.19";

    private static readonly Dictionary<string, string> Curves = new(StringComparer.Ordinal)
    {
        ["1.2.840.10045.3.1.7"] = "P-256",
        ["1.3.132.0.34"] = "P-384",
        ["1.3.132.0.35"] = "P-521",
    };

    // The signature on the leaf, which is its issuer's algorithm, may be one of these; RSASSA-PSS states its hash in
    // its parameters and is read apart. The same table verifies a certificate's signature with its own key.
    private static readonly Dictionary<string, (string Kind, HashAlgorithmName Hash)> Signatures = new(StringComparer.Ordinal)
    {
        ["1.2.840.10045.4.3.2"] = ("ECDSA", HashAlgorithmName.SHA256),
        ["1.2.840.10045.4.3.3"] = ("ECDSA", HashAlgorithmName.SHA384),
        ["1.2.840.10045.4.3.4"] = ("ECDSA", HashAlgorithmName.SHA512),
        ["1.2.840.113549.1.1.11"] = ("RSA", HashAlgorithmName.SHA256),
        ["1.2.840.113549.1.1.12"] = ("RSA", HashAlgorithmName.SHA384),
        ["1.2.840.113549.1.1.13"] = ("RSA", HashAlgorithmName.SHA512),
        [MLDsa44] = ("ML-DSA", default),
        [MLDsa65] = ("ML-DSA", default),
        [MLDsa87] = ("ML-DSA", default),
    };

    private static readonly Dictionary<string, HashAlgorithmName> PssHashes = new(StringComparer.Ordinal)
    {
        ["2.16.840.1.101.3.4.2.1"] = HashAlgorithmName.SHA256,
        ["2.16.840.1.101.3.4.2.2"] = HashAlgorithmName.SHA384,
        ["2.16.840.1.101.3.4.2.3"] = HashAlgorithmName.SHA512,
    };

    // The white space PEM allows around and inside a block (RFC 7468).
    private static readonly SearchValues<byte> PemWhiteSpace = SearchValues.Create(" \t\n\r"u8);

    // The chain statuses of a .cert without a -ca.pem that only say its top was not checked against a root.
    private const X509ChainStatusFlags AllowedStatusesWithoutRoot =
        X509ChainStatusFlags.PartialChain | X509ChainStatusFlags.UntrustedRoot;

    [GeneratedRegex(@"^(?<base>[A-Za-z0-9][A-Za-z0-9.-]{0,63})(?<suffix>\.cert|\.key|-ca\.pem)\z", RegexOptions.CultureInvariant)]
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

        var baseName = selected[..^".cert".Length];
        return new TlsSelection(selected, baseName + ".key", baseName + "-ca.pem");
    }

    /// <summary>
    /// The certificate the start presents. With no TLS file at all, Development draws one in memory
    /// (<see cref="CreateEphemeral"/>) and every other environment stops. Otherwise the selected pair is loaded and
    /// checked, in Development too: TLS files that do not make a pair, or a pair that fails a check, stop the start.
    /// Throws <see cref="InvalidOperationException"/>, whose message names the file and the check, and never a key.
    /// <paramref name="missingCertificateHint"/> is the caller's sentence on where the TLS files come from, which ends
    /// the message of a start without one.
    /// </summary>
    public static ServerCertificate Load(TlsFiles files, TlsHostPolicy policy, bool development, DateTimeOffset now,
        string missingCertificateHint)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(policy);
        if (files.Names.Count == 0)
        {
            return development
                ? CreateEphemeral(policy, now)
                : throw new InvalidOperationException(
                    $"No TLS certificate was passed: CREDENTIALS_DIRECTORY holds no tls_ file. {missingCertificateHint}");
        }

        var selection = Select(files.Names) ?? throw new InvalidOperationException(
            $"No TLS certificate was passed: the TLS files ({FormatNames(files.Names.Order(StringComparer.Ordinal))}) "
            + "hold no <name>.cert, and a key or a root alone is not a pair. atr-web-certificate.sh check names what "
            + "the certificate directory holds.");
        return Load(selection, files, policy, now);
    }

    /// <summary>
    /// The Development fallback where no TLS file was passed at all: a self-signed ECDSA P-384 leaf for
    /// <see cref="TlsHostPolicy.SessionHost"/>, drawn in memory, which no client can verify and which changes on every
    /// start. The names it holds are checked as a file's are.
    /// </summary>
    public static ServerCertificate CreateEphemeral(TlsHostPolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var request = new CertificateRequest(new X500DistinguishedName("CN=" + policy.SessionHost), key,
            HashAlgorithmName.SHA384);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(policy.SessionHost);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ServerAuth)], false));
        var leaf = request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(30));
        try
        {
            const string source = "a self-signed certificate drawn at start";
            ValidateHostCoverage(leaf, policy, source);
            return new ServerCertificate(source, leaf, [], null, "ECDSA P-384", isEphemeral: true);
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

    internal static DateTimeOffset NotAfterOf(X509Certificate2 certificate) =>
        new DateTimeOffset(certificate.NotAfter).ToUniversalTime();

    private static DateTimeOffset NotBeforeOf(X509Certificate2 certificate) =>
        new DateTimeOffset(certificate.NotBefore).ToUniversalTime();

    /// <summary>
    /// Loads the selected pair and runs the start checks on it, every one at <paramref name="now"/>. Every certificate
    /// read is disposed when a check fails; on success the result holds them, apart from the keyless copy of the leaf.
    /// </summary>
    private static ServerCertificate Load(TlsSelection selection, TlsFiles files, TlsHostPolicy policy, DateTimeOffset now)
    {
        var owned = new List<X509Certificate2>();
        try
        {
            var fileCertificates = ReadCertificates(files.Read(selection.CertificateFile)
                ?? throw Refused(selection.CertificateFile, "could not be read"), selection.CertificateFile, owned);
            var leaf = ReadLeafWithKey(fileCertificates[0], files, selection);
            owned.Add(leaf);
            X509Certificate2? root = null;
            if (files.Read(selection.RootCertificateFile) is { } rootBytes)
            {
                var roots = ReadCertificates(rootBytes, selection.RootCertificateFile, owned);
                root = roots.Count == 1
                    ? roots[0]
                    : throw Refused(selection.RootCertificateFile,
                        $"holds {roots.Count} certificates; it holds the one root the chain ends in");
            }
            else if (selection.CertificateFile == GeneratedBase + ".cert")
            {
                throw Refused(selection.CertificateFile,
                    $"is the generated pair, which is checked under its root, and {selection.RootCertificateFile} is missing");
            }

            var intermediates = new X509Certificate2Collection(fileCertificates.Skip(1).ToArray());
            var algorithm = CheckLeaf(leaf, selection.CertificateFile);
            CheckDates([leaf, .. intermediates], root, selection, now);
            CheckChain(leaf, intermediates, root, selection, now);
            ValidateHostCoverage(leaf, policy, selection.CertificateFile);
            var loaded = new ServerCertificate(selection.CertificateFile, leaf, intermediates, root, algorithm);
            CheckSentChain(loaded, selection);
            fileCertificates[0].Dispose();
            return loaded;
        }
        catch
        {
            foreach (var certificate in owned)
            {
                certificate.Dispose();
            }

            throw;
        }
    }

    /// <summary>
    /// The handshake sends the intermediates of the .cert, all of them and no other. The runtime builds the context's
    /// chain again under the host's trust store and stops at the first root it trusts there, so a .cert whose
    /// intermediate is a cross-signed form of a root the host trusts would be sent shorter than it is.
    /// </summary>
    private static void CheckSentChain(ServerCertificate loaded, TlsSelection selection)
    {
        var sent = loaded.Context.IntermediateCertificates.Select(certificate => certificate.Thumbprint).ToList();
        var held = loaded.Intermediates.Select(certificate => certificate.Thumbprint).ToList();
        if (!sent.SequenceEqual(held, StringComparer.Ordinal))
        {
            loaded.Dispose();
            throw Refused(selection.CertificateFile, $"holds {held.Count} intermediate(s), and the handshake would send "
                + $"{sent.Count}: this host's trust store holds a root the chain reaches first, so a client that trusts "
                + "the -ca.pem alone would not verify it; leave that certificate out of the .cert");
        }
    }

    /// <summary>
    /// The leaf with the key of <see cref="TlsSelection.PrivateKeyFile"/>: one private key in PEM, not encrypted, since
    /// the service starts unattended. The loader decodes nothing of the key itself: it reads the block's label from the
    /// bytes, hands the text to the runtime once, and clears the bytes and the text afterwards.
    /// </summary>
    private static X509Certificate2 ReadLeafWithKey(X509Certificate2 keyless, TlsFiles files, TlsSelection selection)
    {
        var keyBytes = files.Read(selection.PrivateKeyFile) ?? throw Refused(selection.CertificateFile,
            $"has no key: {selection.PrivateKeyFile} is missing, and a certificate is not presented without its key");
        char[]? keyText = null;
        try
        {
            if (FindPem(keyBytes, selection.PrivateKeyFile) is not [{ Label: "PRIVATE KEY" or "EC PRIVATE KEY" or "RSA PRIVATE KEY" }])
            {
                throw Refused(selection.PrivateKeyFile, "is not one private key in PEM without encryption");
            }

            // FindPem refused every byte outside ASCII, so each byte is one character.
            keyText = new char[keyBytes.Length];
            Encoding.ASCII.GetChars(keyBytes, keyText);
            return X509Certificate2.CreateFromPem(PemEncoding.Write("CERTIFICATE", keyless.RawData), keyText);
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            // The runtime reports a key that does not match the leaf as an ArgumentException.
            throw Refused(selection.PrivateKeyFile,
                $"is not the key of the leaf in {selection.CertificateFile} ({exception.Message})");
        }
        finally
        {
            if (keyText is not null)
            {
                Array.Clear(keyText);
            }

            CryptographicOperations.ZeroMemory(keyBytes);
        }
    }

    /// <summary>The certificates of a <c>.cert</c> or a <c>-ca.pem</c>: PEM certificate blocks and white space alone,
    /// at least one. A private key or any other block is refused. Each certificate read joins <paramref name="owned"/>
    /// at once, so a failure further on disposes it.</summary>
    private static List<X509Certificate2> ReadCertificates(byte[] bytes, string file, List<X509Certificate2> owned)
    {
        var certificates = new List<X509Certificate2>();
        foreach (var (label, base64) in FindPem(bytes, file))
        {
            if (label != "CERTIFICATE")
            {
                throw Refused(file, $"holds a {label} block; it holds certificates alone");
            }

            try
            {
                var certificate = X509CertificateLoader.LoadCertificate(
                    Convert.FromBase64String(Encoding.ASCII.GetString(bytes.AsSpan(base64))));
                owned.Add(certificate);
                certificates.Add(certificate);
            }
            catch (Exception exception) when (exception is CryptographicException or FormatException)
            {
                throw Refused(file, $"holds a certificate that cannot be read ({exception.Message})");
            }
        }

        return certificates.Count > 0 ? certificates : throw Refused(file, "holds no certificate");
    }

    /// <summary>The PEM blocks of a file, each as its label and the range of its base64 text, with nothing but white
    /// space around them. A byte outside printable ASCII and white space, or text outside a block, is refused.</summary>
    private static List<(string Label, Range Base64)> FindPem(byte[] bytes, string file)
    {
        foreach (var value in bytes)
        {
            if (value is > 0x7e or < 0x20 and not ((byte)'\t' or (byte)'\n' or (byte)'\r'))
            {
                throw Refused(file, "is not PEM: it holds a byte outside printable ASCII");
            }
        }

        var blocks = new List<(string, Range)>();
        var offset = 0;
        while (PemEncoding.TryFindUtf8(bytes.AsSpan(offset), out var fields))
        {
            if (!IsWhiteSpace(bytes.AsSpan(offset, fields.Location.Start.Value)))
            {
                throw Refused(file, "is not PEM: it holds text outside a block");
            }

            blocks.Add((Encoding.ASCII.GetString(bytes.AsSpan(offset)[fields.Label]),
                (offset + fields.Base64Data.Start.Value)..(offset + fields.Base64Data.End.Value)));
            offset += fields.Location.End.Value;
        }

        return IsWhiteSpace(bytes.AsSpan(offset)) ? blocks : throw Refused(file, "is not PEM: it holds text outside a block");
    }

    private static bool IsWhiteSpace(ReadOnlySpan<byte> bytes) => !bytes.ContainsAnyExcept(PemWhiteSpace);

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
        if (!Signatures.ContainsKey(signature) && !(signature == RsassaPss && PssHashes.ContainsKey(ReadPssHashOid(leaf))))
        {
            throw Refused(file, $"holds a leaf signed with {Describe(leaf.SignatureAlgorithm)}"
                + (signature == RsassaPss ? $" and the hash {ReadPssHashOid(leaf)}" : "")
                + "; the service takes ECDSA or RSA with SHA-256 or stronger, or ML-DSA");
        }

        var (name, accepted) = InspectPublicKey(leaf);
        return accepted
            ? name
            : throw Refused(file, $"holds a leaf whose key is {name}; the service takes ECDSA on P-256, P-384 or "
                + "P-521, RSA of 3072 bits or more, ML-DSA-65 or ML-DSA-87");
    }

    /// <summary>The leaf's public key as a person reads it, and whether the service takes it. The curve comes from the
    /// key's algorithm parameters, an ML-DSA set from the key's object identifier.</summary>
    private static (string Name, bool Accepted) InspectPublicKey(X509Certificate2 leaf)
    {
        switch (leaf.PublicKey.Oid.Value)
        {
            case EcPublicKey:
                string? curve = null;
                try
                {
                    curve = new AsnReader(leaf.PublicKey.EncodedParameters?.RawData ?? [], AsnEncodingRules.DER)
                        .ReadObjectIdentifier();
                }
                catch (AsnContentException)
                {
                    // Explicit or implicit curve parameters, which no client takes from a server.
                }

                return curve is null ? ("ECDSA on an unnamed curve", false)
                    : Curves.TryGetValue(curve, out var named) ? ("ECDSA " + named, true)
                    : ("ECDSA on " + Describe(new Oid(curve)), false);
            case RsaEncryption:
                using (var key = leaf.GetRSAPublicKey())
                {
                    return key?.KeySize >= 3072 ? ("RSA " + key.KeySize, true) : ($"RSA of {key?.KeySize} bits", false);
                }

            case MLDsa65:
                return ("ML-DSA-65", true);
            case MLDsa87:
                return ("ML-DSA-87", true);
            default:
                return (Describe(leaf.PublicKey.Oid), false);
        }
    }

    private static string Describe(Oid oid) => oid.FriendlyName is { Length: > 0 } name ? $"{name} ({oid.Value})" : oid.Value ?? "?";

    /// <summary>The hash algorithm an RSASSA-PSS signature names in its parameters; SHA-1 when they do not name one,
    /// as RFC 4055 sets the default.</summary>
    private static string ReadPssHashOid(X509Certificate2 certificate)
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

    /// <summary>
    /// Each certificate of the <c>.cert</c> and the root are valid at <paramref name="now"/>: from <c>notBefore</c> up
    /// to and not including <c>notAfter</c>, as OpenSSL, which builds the chain here and verifies it in
    /// atr-web-certificate.sh, counts it. RFC 5280 states an inclusive end; the exclusive one is the choice that
    /// agrees with the verifier the host runs.
    /// </summary>
    private static void CheckDates(IReadOnlyList<X509Certificate2> fileCertificates, X509Certificate2? root,
        TlsSelection selection, DateTimeOffset now)
    {
        for (var position = 0; position < fileCertificates.Count; position++)
        {
            CheckDates(fileCertificates[position], selection.CertificateFile, $"certificate {position}", now);
        }

        if (root is not null)
        {
            CheckDates(root, selection.RootCertificateFile, "the root", now);
        }
    }

    private static void CheckDates(X509Certificate2 certificate, string file, string which, DateTimeOffset now)
    {
        var notBefore = NotBeforeOf(certificate);
        var notAfter = NotAfterOf(certificate);
        if (now < notBefore)
        {
            throw Refused(file, $"{which} is valid from {notBefore:yyyy-MM-ddTHH:mm:ssZ} only");
        }

        if (now >= notAfter)
        {
            throw Refused(file, $"{which} expired at {notAfter:yyyy-MM-ddTHH:mm:ssZ}");
        }
    }

    /// <summary>
    /// The <c>.cert</c> holds the leaf and its intermediates, each once and issued by the next, and no root; the chain
    /// verifies under the pair's <c>-ca.pem</c>, with that root as its one trust anchor, where there is one. The chain
    /// is built offline at <paramref name="now"/>, and its elements are exactly the certificates of the file, then the
    /// root where there is one: an element from anywhere else would be one the service does not send. A critical
    /// extension the runtime does not know, a signature that does not verify, or a usage outside a TLS server fails it.
    /// </summary>
    private static void CheckChain(X509Certificate2 leaf, X509Certificate2Collection intermediates, X509Certificate2? root,
        TlsSelection selection, DateTimeOffset now)
    {
        List<X509Certificate2> fileCertificates = [leaf, .. intermediates];
        for (var position = 1; position < fileCertificates.Count; position++)
        {
            // A repeat would otherwise read as a link that does not issue the one before; check names it.
            for (var earlier = 0; earlier < position; earlier++)
            {
                if (fileCertificates[position].RawData.AsSpan().SequenceEqual(fileCertificates[earlier].RawData))
                {
                    throw Refused(selection.CertificateFile, $"certificate {position} repeats certificate {earlier}; "
                        + "a .cert holds each certificate once");
                }
            }

            if (root is not null && fileCertificates[position].RawData.AsSpan().SequenceEqual(root.RawData))
            {
                throw Refused(selection.CertificateFile, $"certificate {position} is {selection.RootCertificateFile}; "
                    + "a .cert holds the leaf and its intermediates, and the root goes in the -ca.pem alone");
            }

            if (SignedByOwnKey(fileCertificates[position]))
            {
                throw Refused(selection.CertificateFile, $"certificate {position} is a root, signed by its own key; "
                    + "a .cert holds the leaf and its intermediates, and the root goes in the -ca.pem");
            }
        }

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
            for (var position = 1; position < fileCertificates.Count; position++)
            {
                if (elements.Count <= position || !elements[position].Certificate.RawData.AsSpan()
                        .SequenceEqual(fileCertificates[position].RawData))
                {
                    throw Refused(selection.CertificateFile,
                        $"certificate {position} is not the issuer of certificate {position - 1}; a .cert holds the leaf, then its intermediates, each issued by the next");
                }
            }

            // A self-signed leaf may be its own -ca.pem, and is then the chain's one element.
            var rootIsTheLeaf = root is not null && root.RawData.AsSpan().SequenceEqual(leaf.RawData);
            var expected = fileCertificates.Count + (root is null || rootIsTheLeaf ? 0 : 1);
            if (elements.Count > expected)
            {
                throw Refused(selection.CertificateFile, $"ends in certificate {fileCertificates.Count - 1}, whose issuer "
                    + $"{elements[fileCertificates.Count].Certificate.Subject} came from elsewhere; the service sends the "
                    + "certificates of the .cert alone, so its issuers up to the root go in the .cert");
            }

            if (root is not null)
            {
                if (!built || elements.Count != expected
                    || !elements[^1].Certificate.RawData.AsSpan().SequenceEqual(root.RawData))
                {
                    throw Refused(selection.CertificateFile, $"does not verify under {selection.RootCertificateFile}: {Statuses(chain)}");
                }
            }
            else
            {
                var problems = chain.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (all, status) => all | status.Status);
                // A self-signed top is a root, whatever its signature algorithm: it is the leaf alone, or the .cert
                // ends in a root, which goes in the -ca.pem.
                if (fileCertificates.Count > 1 && problems.HasFlag(X509ChainStatusFlags.UntrustedRoot))
                {
                    throw Refused(selection.CertificateFile, $"certificate {fileCertificates.Count - 1} is a root; a .cert "
                        + "holds the leaf and its intermediates, and the root goes in the -ca.pem");
                }

                if ((problems & ~AllowedStatusesWithoutRoot) != X509ChainStatusFlags.NoError)
                {
                    throw Refused(selection.CertificateFile, $"does not verify: {Statuses(chain)}");
                }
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
    /// Whether the certificate's own public key verifies its signature, which makes it a root, as
    /// <c>openssl verify -check_ss_sig</c> with the certificate as its one trust anchor tells one in
    /// atr-web-certificate.sh. Matching names do not: a CA's key-rollover intermediate carries its issuer's name and
    /// is signed by another key (RFC 5280, 3.2). A signature this check cannot verify, an algorithm outside
    /// <see cref="Signatures"/> or RSASSA-PSS with a salt that is not the hash's length, counts as not signed by the
    /// certificate's own key, and the chain check places the certificate.
    /// </summary>
    private static bool SignedByOwnKey(X509Certificate2 certificate)
    {
        try
        {
            var outer = new AsnReader(certificate.RawData, AsnEncodingRules.DER).ReadSequence();
            var signed = outer.ReadEncodedValue();
            var algorithm = outer.ReadSequence().ReadObjectIdentifier();
            var signature = outer.ReadBitString(out _);
            if (algorithm == RsassaPss)
            {
                using var key = certificate.GetRSAPublicKey();
                return PssHashes.TryGetValue(ReadPssHashOid(certificate), out var pssHash)
                    && key?.VerifyData(signed.Span, signature, pssHash, RSASignaturePadding.Pss) == true;
            }

            if (!Signatures.TryGetValue(algorithm, out var scheme))
            {
                return false;
            }

            switch (scheme.Kind)
            {
                case "ECDSA":
                    using (var key = certificate.GetECDsaPublicKey())
                    {
                        return key?.VerifyData(signed.Span, signature, scheme.Hash, DSASignatureFormat.Rfc3279DerSequence) == true;
                    }

                case "RSA":
                    using (var key = certificate.GetRSAPublicKey())
                    {
                        return key?.VerifyData(signed.Span, signature, scheme.Hash, RSASignaturePadding.Pkcs1) == true;
                    }

                default:
                    // The key's object identifier names the same parameter set as the signature's, and the key is the
                    // raw public key the certificate's bit string holds (RFC 9881).
                    if (!MLDsa.IsSupported || certificate.PublicKey.Oid.Value != algorithm)
                    {
                        return false;
                    }

                    var parameters = algorithm switch
                    {
                        MLDsa44 => MLDsaAlgorithm.MLDsa44,
                        MLDsa65 => MLDsaAlgorithm.MLDsa65,
                        _ => MLDsaAlgorithm.MLDsa87,
                    };
                    using (var key = MLDsa.ImportMLDsaPublicKey(parameters, certificate.PublicKey.EncodedKeyValue.RawData))
                    {
                        return key.VerifyData(signed.Span, signature);
                    }
            }
        }
        catch (Exception exception) when (exception is AsnContentException or CryptographicException)
        {
            return false;
        }
    }

    /// <summary>
    /// <c>AllowedHosts</c> is not empty and holds no wildcard; each of its names is a DNS name of the certificate, or
    /// one of its IP addresses for an address literal; <c>Session:Host</c> is a DNS name among them. A name the
    /// certificate holds beyond those grants nothing.
    /// </summary>
    private static void ValidateHostCoverage(X509Certificate2 leaf, TlsHostPolicy policy, string source)
    {
        var alternativeNames = leaf.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        var dnsNames = alternativeNames?.EnumerateDnsNames().ToList() ?? [];
        var addresses = alternativeNames?.EnumerateIPAddresses().ToList() ?? [];
        if (policy.AllowedHosts.Count == 0)
        {
            throw new InvalidOperationException("AllowedHosts is empty; it holds the names of the certificate clients use.");
        }

        foreach (var host in policy.AllowedHosts)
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
                        $"AllowedHosts holds {host}, which is not an IP address of {source} ({FormatNames(addresses.Select(item => item.ToString()))}).");
                }
            }
            else if (Uri.CheckHostName(host) == UriHostNameType.Dns)
            {
                if (!dnsNames.Contains(host, StringComparer.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"AllowedHosts holds {host}, which is not a DNS name of {source} ({FormatNames(dnsNames)}).");
                }
            }
            else
            {
                throw new InvalidOperationException($"AllowedHosts holds {host}, which is neither a host name nor an IP address.");
            }
        }

        if (Uri.CheckHostName(policy.SessionHost) != UriHostNameType.Dns
            || !policy.AllowedHosts.Contains(policy.SessionHost, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Session:Host is {policy.SessionHost}; it is a DNS name that AllowedHosts holds, so that the browser's session works under a name of the certificate.");
        }
    }

    private static string FormatNames(IEnumerable<string> names) =>
        names.ToList() is { Count: > 0 } list ? string.Join(", ", list) : "none";

    private static InvalidOperationException Refused(string file, string reason) =>
        new($"The TLS certificate is refused: {file} {reason}.");
}
