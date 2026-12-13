using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using ATR.WebUI.ServiceInterface.Access;

namespace ATR.WebUI.Tests;

/// <summary>The key a test certificate is drawn with.</summary>
#pragma warning disable CA1515 // public: test methods take it as a parameter
public enum TestKey
#pragma warning restore CA1515
{
    P256,
    P384,
    BrainpoolP256,
    Rsa2048,
    Rsa3072,
    Rsa3072Pss,
    MLDsa44,
    MLDsa65,
    MLDsa87,
}

/// <summary>Signs as <c>inner</c> does and names another algorithm in the certificate.</summary>
internal sealed class MislabelledSigner(X509SignatureGenerator inner, string oid) : X509SignatureGenerator
{
    public override byte[] GetSignatureAlgorithmIdentifier(HashAlgorithmName hashAlgorithm)
    {
        var writer = new System.Formats.Asn1.AsnWriter(System.Formats.Asn1.AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(oid);
        }

        return writer.Encode();
    }

    public override byte[] SignData(byte[] data, HashAlgorithmName hashAlgorithm) => inner.SignData(data, hashAlgorithm);

    protected override PublicKey BuildPublicKey() => inner.PublicKey;
}

/// <summary>A certificate drawn in memory, its private key in PEM, and the signer of what it issues.</summary>
internal sealed class TestPair
{
    public required X509Certificate2 Certificate { get; init; }

    public required string KeyPem { get; init; }

    public required X509SignatureGenerator Signer { get; init; }

    public string CertificatePem => PemEncoding.WriteString("CERTIFICATE", Certificate.RawData) + "\n";
}

/// <summary>
/// Certificates for the tests, drawn in memory for each run, so no key is in the source and no test reads a key file
/// from disk: the sandbox an agent session runs in classes <c>*.key</c> and <c>*.pem</c> as the operator's files.
/// The shapes are the ones <c>tests/packaging/certificate.sh</c> builds with openssl: a root whose authority key
/// identifier is its own subject key identifier, intermediates and leaves that name their issuer's key.
/// </summary>
internal static class TestPki
{
    public static readonly DateTimeOffset From = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset Until = new(2040, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private const string ServerAuth = "1.3.6.1.5.5.7.3.1";

    /// <param name="signatureOid">Names this signature algorithm in the certificate, while the key signs as it
    /// would: a certificate whose algorithm a check does not take.</param>
    public static TestPair Root(string name = "Test Root", DateTimeOffset? from = null, DateTimeOffset? until = null,
        TestKey key = TestKey.P256, string? signatureOid = null) =>
        Issue(name, null, key, from, until, AddAuthority, signatureOid);

    /// <summary>A CA issued by <paramref name="issuer"/>. With the issuer's own name, it is the certificate a CA's key
    /// rollover issues: the same name, another key. <paramref name="change"/> adds or replaces extensions.</summary>
    public static TestPair Intermediate(TestPair issuer, string? name = null, DateTimeOffset? from = null,
        DateTimeOffset? until = null, TestKey key = TestKey.P256, Action<CertificateRequest>? change = null) =>
        Issue(name ?? "Test Intermediate", issuer, key, from, until, request =>
        {
            AddAuthority(request);
            change?.Invoke(request);
        });

    /// <summary>A TLS server certificate for <paramref name="dnsNames"/> and <paramref name="addresses"/>, issued by
    /// <paramref name="issuer"/> or, without one, signed by its own key. <paramref name="change"/> adds or replaces
    /// extensions after the usual ones.</summary>
    public static TestPair Leaf(TestPair? issuer, IEnumerable<string> dnsNames, IEnumerable<string>? addresses = null,
        TestKey key = TestKey.P256, DateTimeOffset? from = null, DateTimeOffset? until = null,
        Action<CertificateRequest>? change = null, string? signatureOid = null)
    {
        var dns = dnsNames.ToList();
        return Issue(dns.FirstOrDefault() ?? "Test Leaf", issuer, key, from, until, request =>
        {
            var names = new SubjectAlternativeNameBuilder();
            foreach (var name in dns)
            {
                names.AddDnsName(name);
            }

            foreach (var address in addresses ?? [])
            {
                names.AddIpAddress(IPAddress.Parse(address));
            }

            request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ServerAuth)], false));
            change?.Invoke(request);
        }, signatureOid);
    }

    /// <summary>Puts <paramref name="extension"/> in place of the request's extension of the same type.</summary>
    public static void Replace(CertificateRequest request, X509Extension extension)
    {
        foreach (var existing in request.CertificateExtensions.Where(item => item.Oid?.Value == extension.Oid?.Value).ToList())
        {
            request.CertificateExtensions.Remove(existing);
        }

        request.CertificateExtensions.Add(extension);
    }

    /// <summary>The files of one pair as <c>ws-certs.d</c> holds them: <c>&lt;base&gt;.cert</c> (the leaf, then
    /// <paramref name="chain"/>), <c>&lt;base&gt;.key</c>, and <c>&lt;base&gt;-ca.pem</c> where there is a root.</summary>
    public static Dictionary<string, string> Files(string baseName, TestPair leaf, IEnumerable<TestPair>? chain = null,
        TestPair? root = null)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [baseName + ".cert"] = leaf.CertificatePem + string.Concat((chain ?? []).Select(item => item.CertificatePem)),
            [baseName + ".key"] = leaf.KeyPem,
        };
        if (root is not null)
        {
            files[baseName + "-ca.pem"] = root.CertificatePem;
        }

        return files;
    }

    /// <summary>The TLS files a test host reads in place of the credentials directory; each read is a new array of
    /// the text's UTF-8 bytes, so a test can put a byte outside ASCII in a file.</summary>
    public static TlsFiles TlsFilesOf(IReadOnlyDictionary<string, string> files) =>
        new(files.Keys, name => Encoding.UTF8.GetBytes(files[name]));

    private static void AddAuthority(CertificateRequest request)
    {
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
    }

    private static TestPair Issue(string commonName, TestPair? issuer, TestKey kind, DateTimeOffset? from,
        DateTimeOffset? until, Action<CertificateRequest> extensions, string? signatureOid = null)
    {
        var subject = new X500DistinguishedName("CN=" + commonName);
        var (request, keyPem, signer) = Request(subject, kind);
        var subjectKey = new X509SubjectKeyIdentifierExtension(request.PublicKey, false);
        request.CertificateExtensions.Add(subjectKey);
        request.CertificateExtensions.Add(issuer is null
            ? X509AuthorityKeyIdentifierExtension.CreateFromSubjectKeyIdentifier(subjectKey)
            : X509AuthorityKeyIdentifierExtension.CreateFromCertificate(issuer.Certificate, true, false));
        extensions(request);
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7f;
        var signing = issuer?.Signer ?? signer;
        var certificate = request.Create(issuer?.Certificate.SubjectName ?? subject,
            signatureOid is null ? signing : new MislabelledSigner(signing, signatureOid), from ?? From, until ?? Until, serial);
        return new TestPair { Certificate = certificate, KeyPem = keyPem, Signer = signer };
    }

    // The keys live as long as the run: each pair's signer holds its key.
    private static (CertificateRequest Request, string KeyPem, X509SignatureGenerator Signer) Request(
        X500DistinguishedName subject, TestKey kind)
    {
        switch (kind)
        {
            case TestKey.P256 or TestKey.P384 or TestKey.BrainpoolP256:
                var ec = ECDsa.Create(kind switch
                {
                    TestKey.P256 => ECCurve.NamedCurves.nistP256,
                    TestKey.P384 => ECCurve.NamedCurves.nistP384,
                    _ => ECCurve.NamedCurves.brainpoolP256r1,
                });
                return (new CertificateRequest(subject, ec, kind == TestKey.P384 ? HashAlgorithmName.SHA384 : HashAlgorithmName.SHA256),
                    ec.ExportPkcs8PrivateKeyPem(), X509SignatureGenerator.CreateForECDsa(ec));
            case TestKey.Rsa2048 or TestKey.Rsa3072 or TestKey.Rsa3072Pss:
                var rsa = RSA.Create(kind == TestKey.Rsa2048 ? 2048 : 3072);
                var padding = kind == TestKey.Rsa3072Pss ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1;
                return (new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, padding),
                    rsa.ExportPkcs8PrivateKeyPem(), X509SignatureGenerator.CreateForRSA(rsa, padding));
            default:
                var mlDsa = MLDsa.GenerateKey(kind switch
                {
                    TestKey.MLDsa44 => MLDsaAlgorithm.MLDsa44,
                    TestKey.MLDsa65 => MLDsaAlgorithm.MLDsa65,
                    _ => MLDsaAlgorithm.MLDsa87,
                });
#pragma warning disable SYSLIB5006 // .NET 10 marks the ML-DSA request, signer and key export experimental; the tests draw ML-DSA pairs with them.
                return (new CertificateRequest(subject, mlDsa), mlDsa.ExportPkcs8PrivateKeyPem(),
                    X509SignatureGenerator.CreateForMLDsa(mlDsa));
#pragma warning restore SYSLIB5006
        }
    }
}
