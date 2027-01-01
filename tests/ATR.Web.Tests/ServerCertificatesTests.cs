using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using ATR.Web.Platform.Access;

namespace ATR.Web.Tests;

/// <summary>
/// The selection of a pair and the start checks, over names and bytes: the pairs are drawn in memory, in the shapes
/// <c>tests/packaging/certificate.sh</c> builds with openssl, and no file is read from disk.
/// </summary>
[TestFixture]
public sealed class ServerCertificatesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly TlsHostPolicy Shipped = new(["atr-eye.localhost"], "atr-eye.localhost");
    private static readonly string[] EyeLocalhost = ["atr-eye.localhost"];

    // The host's sentence on where the TLS files come from, as a host other than the application's gives one.
    private const string HostsSentence = "The test's unit passes them.";

    private static ServerCertificate Load(IReadOnlyDictionary<string, string> files, TlsHostPolicy? policy = null,
        bool development = false, DateTimeOffset? now = null) =>
        ServerCertificates.Load(TestPki.TlsFilesOf(files), policy ?? Shipped, development, now ?? Now, HostsSentence);

    private static void AssertRefused(IReadOnlyDictionary<string, string> files, string reason,
        TlsHostPolicy? policy = null, bool development = false, DateTimeOffset? now = null)
    {
        var thrown = Assert.Throws<InvalidOperationException>(() => Load(files, policy, development, now)?.Dispose());
        Assert.That(thrown!.Message, Does.Contain(reason));
    }

    /// <summary>A root, an intermediate and a leaf for atr-eye.localhost, as an operator's pair: the leaf and the
    /// intermediate in the .cert, the root in the -ca.pem.</summary>
    private static (TestPair Root, TestPair Intermediate, TestPair Leaf) Chain(string? intermediateName = null)
    {
        var root = TestPki.Root("Operator-Root");
        var intermediate = TestPki.Intermediate(root, intermediateName ?? "Operator-Intermediate");
        return (root, intermediate, TestPki.Leaf(intermediate, EyeLocalhost));
    }

    // --- Selection ------------------------------------------------------------------------------------------------

    /// <summary>The .cert whose complete file name is last in byte order, as cockpit-tls compares: digits before
    /// upper case before lower case, '-' before '.', and no numeric order.</summary>
    [TestCase(new[] { "0-self-signed.cert", "50-operator.cert" }, "50-operator.cert")]
    [TestCase(new[] { "50-a.cert", "50-B.cert", "9-z.cert", "Z.cert", "a.cert", "a-b.cert" }, "a.cert")]
    [TestCase(new[] { "10-a.cert", "9-a.cert", "100-a.cert" }, "9-a.cert")]
    [TestCase(new[] { "0-self-signed.cert", ".z.cert", "z.CERT", "z.crt", "z.key", "z-ca.pem" }, "0-self-signed.cert")]
    [TestCase(new[] { "a.cert", "a_b.cert", "old_50-x.cert" }, "a.cert")]
    public void TheLastCertificateByCompleteFileNameIsSelected(string[] names, string selected)
    {
        var selection = ServerCertificates.Select(names)!;
        var baseName = selected[..^".cert".Length];
        Assert.That(selection, Is.EqualTo(new TlsSelection(selected, baseName + ".key", baseName + "-ca.pem")));
    }

    [Test]
    public void ANameOutsideTheFormIsNotACertificate()
    {
        var long64 = new string('a', 64) + ".cert";
        var long65 = new string('a', 65) + ".cert";
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ServerCertificates.Select([long65, "-a.cert", "a b.cert", "a.cert.bak", "a.key", "a-ca.pem"]), Is.Null);
            // systemd names a file of a subdirectory after its path with _: old/50-x.cert is tls_old_50-x.cert.
            Assert.That(ServerCertificates.Select(["a_b.cert", "old_50-x.cert"]), Is.Null);
            Assert.That(ServerCertificates.Select([long64])?.CertificateFile, Is.EqualTo(long64));
        }
    }

    // --- What is passed ---------------------------------------------------------------------------------------------

    [Test]
    public void NoTlsFileStopsTheStartOutsideDevelopment() =>
        AssertRefused(new Dictionary<string, string>(),
            "No TLS certificate was passed: CREDENTIALS_DIRECTORY holds no tls_ file. The test's unit passes them.");

    [Test]
    public void NoTlsFileInDevelopmentDrawsACertificateForTheSessionHost()
    {
        using var drawn = Load(new Dictionary<string, string>(), new TlsHostPolicy(["atr-eye-dev.localhost"], "atr-eye-dev.localhost"),
            development: true);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(drawn.IsEphemeral, Is.True);
            Assert.That(drawn.Algorithm, Is.EqualTo("ECDSA P-384"));
            Assert.That(drawn.Leaf.HasPrivateKey, Is.True);
            Assert.That(drawn.Leaf.MatchesHostname("atr-eye-dev.localhost"), Is.True);
        }
    }

    /// <summary>A part of a set stops the start in Development too: only no TLS file at all draws a certificate.</summary>
    [TestCase("a key alone", "50-x.key")]
    [TestCase("a root alone", "50-x-ca.pem")]
    [TestCase("a file outside the form", "50-x.crt")]
    public void TlsFilesWithoutACertificateStopTheStart(string label, string name)
    {
        var (root, _, leaf) = Chain();
        var content = name.EndsWith(".key", StringComparison.Ordinal) ? leaf.KeyPem : root.CertificatePem;
        var files = new Dictionary<string, string> { [name] = content };
        AssertRefused(files, "hold no <name>.cert", development: true);
        AssertRefused(files, "hold no <name>.cert");
    }

    [Test]
    public void ACertificateWithoutItsKeyStopsTheStart()
    {
        var (root, intermediate, leaf) = Chain();
        var files = TestPki.Files("50-x", leaf, [intermediate], root);
        files.Remove("50-x.key");
        AssertRefused(files, "50-x.cert has no key: 50-x.key is missing", development: true);
    }

    /// <summary>The selected pair is the one checked: a broken pair of the operator's is not replaced by an earlier
    /// pair that would pass.</summary>
    [Test]
    public void TheSelectedPairDoesNotFallBackToAnEarlierOne()
    {
        var (root, intermediate, leaf) = Chain();
        var files = TestPki.Files(ServerCertificates.GeneratedBase, TestCredentials.TlsLeaf, root: TestCredentials.TlsRoot);
        foreach (var (name, content) in TestPki.Files("50-x", leaf, [intermediate], root))
        {
            files[name] = content;
        }

        files["50-x.key"] = TestCredentials.TlsLeaf.KeyPem;
        AssertRefused(files, "50-x.key is not the key of the leaf in 50-x.cert");
    }

    /// <summary>
    /// <c>generate --replace</c> and <c>restore</c> exchange the three files of the generated set one after another,
    /// and systemd copies the directory's files one after another when the service starts, without the script's
    /// lock. A start that falls into an exchange can receive the files of two generations, or a part of one. Every
    /// such set is refused, so the service does not present a leaf beside another generation's key or root; the
    /// next start reads the finished set.
    /// </summary>
    [Test]
    public void AStartInsideAnExchangeOfTheGeneratedSetIsRefused()
    {
        const string Base = ServerCertificates.GeneratedBase;
        var olderRoot = TestPki.Root("Generated Root older");
        var newerRoot = TestPki.Root("Generated Root newer");
        var older = TestPki.Files(Base, TestPki.Leaf(olderRoot, EyeLocalhost), root: olderRoot);
        var newer = TestPki.Files(Base, TestPki.Leaf(newerRoot, EyeLocalhost), root: newerRoot);
        string[] suffixes = [".cert", ".key", "-ca.pem"];
        using (Assert.EnterMultipleScope())
        {
            // Each file from the older or the newer set, and absent as a third case: 27 sets, two of them whole.
            for (var choice = 0; choice < 27; choice++)
            {
                var files = new Dictionary<string, string>(StringComparer.Ordinal);
                var picks = new[] { choice % 3, choice / 3 % 3, choice / 9 };
                for (var index = 0; index < suffixes.Length; index++)
                {
                    if (picks[index] < 2)
                    {
                        files[Base + suffixes[index]] = (picks[index] == 0 ? older : newer)[Base + suffixes[index]];
                    }
                }

                var label = string.Join(", ", picks.Select((pick, index) =>
                    suffixes[index] + " " + (pick == 0 ? "older" : pick == 1 ? "newer" : "absent")));
                if (picks.All(pick => pick == 0) || picks.All(pick => pick == 1))
                {
                    Assert.That(() => Load(files).Dispose(), Throws.Nothing, label);
                }
                else
                {
                    Assert.That(() => Load(files)?.Dispose(), Throws.InstanceOf<InvalidOperationException>(), label);
                }
            }
        }
    }

    [Test]
    public void TheGeneratedPairNeedsItsRoot()
    {
        var files = TestPki.Files(ServerCertificates.GeneratedBase, TestCredentials.TlsLeaf, root: TestCredentials.TlsRoot);
        files.Remove(ServerCertificates.GeneratedBase + "-ca.pem");
        AssertRefused(files, "0-self-signed.cert is the generated pair, which is checked under its root, and 0-self-signed-ca.pem is missing");
    }

    // --- The PEM form ------------------------------------------------------------------------------------------------

    [Test]
    public void AKeyOfAnotherCertificateIsRefused()
    {
        var (root, intermediate, leaf) = Chain();
        var files = TestPki.Files("50-x", leaf, [intermediate], root);
        files["50-x.key"] = intermediate.KeyPem;
        AssertRefused(files, "50-x.key is not the key of the leaf in 50-x.cert");
    }

    [TestCase("two keys")]
    [TestCase("an encrypted key")]
    [TestCase("text before the key")]
    [TestCase("a certificate")]
    public void AKeyFileThatIsNotOneKeyIsRefused(string shape)
    {
        var (root, intermediate, leaf) = Chain();
        var files = TestPki.Files("50-x", leaf, [intermediate], root);
        files["50-x.key"] = shape switch
        {
            "two keys" => leaf.KeyPem + "\n" + leaf.KeyPem,
            "an encrypted key" => leaf.KeyPem.Replace("PRIVATE KEY", "ENCRYPTED PRIVATE KEY", StringComparison.Ordinal),
            "text before the key" => "key:\n" + leaf.KeyPem,
            _ => leaf.CertificatePem,
        };
        AssertRefused(files, shape == "text before the key" ? "50-x.key is not PEM" : "50-x.key is not one private key in PEM");
    }

    [TestCase(".cert", "PRIVATE KEY", "50-x.cert holds a PRIVATE KEY block")]
    [TestCase("-ca.pem", "PRIVATE KEY", "50-x-ca.pem holds a PRIVATE KEY block")]
    [TestCase(".cert", "text", "50-x.cert is not PEM: it holds text outside a block")]
    [TestCase(".cert", "byte", "50-x.cert is not PEM: it holds a byte outside printable ASCII")]
    [TestCase(".cert", "nothing", "50-x.cert holds no certificate")]
    [TestCase("-ca.pem", "two", "50-x-ca.pem holds 2 certificates")]
    public void APublicFileHoldsCertificatesAlone(string suffix, string extra, string reason)
    {
        var (root, intermediate, leaf) = Chain();
        var files = TestPki.Files("50-x", leaf, [intermediate], root);
        var name = "50-x" + suffix;
        files[name] = extra switch
        {
            "PRIVATE KEY" => files[name] + leaf.KeyPem,
            "text" => files[name] + "issuer: Operator-Root\n",
            "byte" => files[name] + "é\n",
            "nothing" => "\n",
            _ => files[name] + intermediate.CertificatePem,
        };
        AssertRefused(files, reason);
    }

    // --- The leaf ----------------------------------------------------------------------------------------------------

    [TestCase(TestKey.P256, "ECDSA P-256")]
    [TestCase(TestKey.P384, "ECDSA P-384")]
    [TestCase(TestKey.Rsa3072, "RSA 3072")]
    public void TheLeafsKeyIsNamed(TestKey key, string algorithm)
    {
        var root = TestPki.Root();
        using var loaded = Load(TestPki.Files("50-x", TestPki.Leaf(root, EyeLocalhost, key: key), root: root));
        Assert.That(loaded.Algorithm, Is.EqualTo(algorithm));
    }

    [TestCase(TestKey.MLDsa65, "ML-DSA-65")]
    [TestCase(TestKey.MLDsa87, "ML-DSA-87")]
    public void AnMLDsaPairLoads(TestKey key, string algorithm)
    {
        if (!MLDsa.IsSupported)
        {
            Assert.Ignore("This runtime's OpenSSL has no ML-DSA.");
        }

        var root = TestPki.Root(key: key);
        using var loaded = Load(TestPki.Files("50-x", TestPki.Leaf(root, EyeLocalhost, key: key), root: root));
        Assert.That(loaded.Algorithm, Is.EqualTo(algorithm));
    }

    [TestCase(TestKey.Rsa2048, "whose key is RSA of 2048 bits")]
    [TestCase(TestKey.BrainpoolP256, "whose key is ECDSA on brainpoolP256r1")]
    [TestCase(TestKey.MLDsa44, "whose key is ")]
    public void AKeyOutsideTheListIsRefused(TestKey key, string reason)
    {
        if (key == TestKey.MLDsa44 && !MLDsa.IsSupported)
        {
            Assert.Ignore("This runtime's OpenSSL has no ML-DSA.");
        }

        // .NET signs an ML-DSA request under an ML-DSA issuer alone: it has no hash to name for another one.
        var root = TestPki.Root(key: key == TestKey.MLDsa44 ? TestKey.MLDsa65 : TestKey.P256);
        AssertRefused(TestPki.Files("50-x", TestPki.Leaf(root, EyeLocalhost, key: key), root: root), reason);
    }

    [TestCase("a CA", "holds a leaf that is a CA certificate")]
    [TestCase("client authentication", "whose extended key usage lacks serverAuth")]
    [TestCase("key encipherment", "whose key usage lacks digitalSignature")]
    [TestCase("an unknown critical extension", "HasNotSupportedCriticalExtension")]
    public void ALeafThatDoesNotServeTlsIsRefused(string shape, string reason)
    {
        var (root, intermediate, _) = Chain();
        var leaf = TestPki.Leaf(intermediate, EyeLocalhost, change: request =>
        {
            switch (shape)
            {
                case "a CA":
                    TestPki.Replace(request, new X509BasicConstraintsExtension(true, false, 0, true));
                    break;
                case "client authentication":
                    TestPki.Replace(request, new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.2")], false));
                    break;
                case "key encipherment":
                    TestPki.Replace(request, new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment, true));
                    break;
                default:
                    request.CertificateExtensions.Add(new X509Extension(new Oid("1.3.6.1.4.1.99999.1"), [0x05, 0x00], true));
                    break;
            }
        });
        AssertRefused(TestPki.Files("50-x", leaf, [intermediate], root), reason);
    }

    // --- Dates -------------------------------------------------------------------------------------------------------

    /// <summary>A certificate is valid from its notBefore up to and not including its notAfter, as OpenSSL counts
    /// it; every certificate of a pair is checked at the one time of the load.</summary>
    [TestCase("leaf", -1, true)]
    [TestCase("leaf", 0, false)]
    [TestCase("leaf", 1, false)]
    [TestCase("intermediate", -1, true)]
    [TestCase("intermediate", 0, false)]
    [TestCase("intermediate", 1, false)]
    [TestCase("root", -1, true)]
    [TestCase("root", 0, false)]
    [TestCase("root", 1, false)]
    public void ACertificateEndsAtItsNotAfter(string which, int seconds, bool valid)
    {
        var end = new DateTimeOffset(2027, 1, 14, 12, 0, 0, TimeSpan.Zero);
        var root = TestPki.Root("Operator-Root", until: which == "root" ? end : null);
        var intermediate = TestPki.Intermediate(root, until: which == "intermediate" ? end : null);
        var leaf = TestPki.Leaf(intermediate, EyeLocalhost, until: which == "leaf" ? end : null);
        var files = TestPki.Files("50-x", leaf, [intermediate], root);
        var now = end.AddSeconds(seconds);
        if (valid)
        {
            using var loaded = Load(files, now: now);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(loaded.EarliestChainExpiry, Is.EqualTo(end));
                Assert.That(loaded.LeafNotAfter, Is.EqualTo(which == "leaf" ? end : TestPki.Until));
            }
        }
        else
        {
            var file = which == "root" ? "50-x-ca.pem the root" : "50-x.cert certificate " + (which == "leaf" ? 0 : 1);
            AssertRefused(files, $"{file} expired at 2027-01-14T12:00:00Z", now: now);
        }
    }

    [TestCase(-1, false)]
    [TestCase(0, true)]
    public void ACertificateStartsAtItsNotBefore(int seconds, bool valid)
    {
        var start = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
        var root = TestPki.Root();
        var files = TestPki.Files("50-x", TestPki.Leaf(root, EyeLocalhost, from: start), root: root);
        if (valid)
        {
            Load(files, now: start.AddSeconds(seconds)).Dispose();
        }
        else
        {
            AssertRefused(files, "certificate 0 is valid from 2026-12-20T00:00:00Z only", now: start.AddSeconds(seconds));
        }
    }

    // --- The chain ---------------------------------------------------------------------------------------------------

    /// <summary>The service sends the .cert's intermediates, so a client that trusts the root alone, with no cached
    /// intermediate and no network, verifies the chain.</summary>
    [Test]
    public void ALeafUnderAnIntermediateLoadsWithItsIntermediate()
    {
        var (root, intermediate, leaf) = Chain();
        using var loaded = Load(TestPki.Files("50-x", leaf, [intermediate], root));
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(root.Certificate);
        chain.ChainPolicy.ExtraStore.AddRange(loaded.Intermediates);
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationTime = Now.UtcDateTime;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(loaded.Source, Is.EqualTo("50-x.cert"));
            Assert.That(loaded.Leaf.Thumbprint, Is.EqualTo(leaf.Certificate.Thumbprint));
            Assert.That(loaded.Intermediates.Select(item => item.Thumbprint), Is.EqualTo(new[] { intermediate.Certificate.Thumbprint }));
            Assert.That(loaded.Root?.Thumbprint, Is.EqualTo(root.Certificate.Thumbprint));
            Assert.That(chain.Build(loaded.Leaf), Is.True, string.Join("; ", chain.ChainStatus.Select(status => status.Status)));
        }

        foreach (var element in chain.ChainElements)
        {
            element.Certificate.Dispose();
        }
    }

    /// <summary>An operator's pair may come without a -ca.pem: the .cert's own links are checked, and its top is
    /// not checked against a root.</summary>
    [Test]
    public void AnOperatorsPairWithoutARootLoads()
    {
        var (_, intermediate, leaf) = Chain();
        using var withIntermediate = Load(TestPki.Files("50-x", leaf, [intermediate]));
        using var alone = Load(TestPki.Files("50-y", TestPki.Leaf(null, EyeLocalhost)));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(withIntermediate.Root, Is.Null);
            Assert.That(withIntermediate.Intermediates, Has.Count.EqualTo(1));
            Assert.That(alone.Intermediates, Is.Empty);
        }
    }

    [Test]
    public void IntermediatesOutOfOrderAreRefused()
    {
        var root = TestPki.Root();
        var upper = TestPki.Intermediate(root, "Upper");
        var lower = TestPki.Intermediate(upper, "Lower");
        var leaf = TestPki.Leaf(lower, EyeLocalhost);
        Load(TestPki.Files("50-x", leaf, [lower, upper], root)).Dispose();
        AssertRefused(TestPki.Files("50-x", leaf, [upper, lower], root), "certificate 1 is not the issuer of certificate 0");
    }

    /// <summary>A repeated intermediate passes openssl's link-by-link check as its own issuer, so the refusal names the
    /// repeat, with a -ca.pem and without one.</summary>
    [Test]
    public void ARepeatedCertificateIsRefused()
    {
        var (root, intermediate, leaf) = Chain();
        AssertRefused(TestPki.Files("50-x", leaf, [intermediate, intermediate], root),
            "certificate 2 repeats certificate 1; a .cert holds each certificate once");
        AssertRefused(TestPki.Files("50-x", leaf, [intermediate, intermediate]),
            "certificate 2 repeats certificate 1");
    }

    [Test]
    public void AMissingIntermediateIsRefused()
    {
        var (root, _, leaf) = Chain();
        AssertRefused(TestPki.Files("50-x", leaf, root: root), "50-x.cert does not verify under 50-x-ca.pem");
    }

    [Test]
    public void ARootTheChainDoesNotEndInIsRefused()
    {
        var (_, intermediate, leaf) = Chain();
        AssertRefused(TestPki.Files("50-x", leaf, [intermediate], TestPki.Root("Operator-Root")),
            "50-x.cert does not verify under 50-x-ca.pem");
    }

    /// <summary>A .cert holds the leaf and its intermediates: the pair's root after them is refused, by its bytes,
    /// and so is a root without a -ca.pem, by its signature.</summary>
    [Test]
    public void ARootInsideTheCertIsRefused()
    {
        var (root, intermediate, leaf) = Chain();
        AssertRefused(TestPki.Files("50-x", leaf, [intermediate, root], root),
            "certificate 2 is 50-x-ca.pem; a .cert holds the leaf and its intermediates");
        AssertRefused(TestPki.Files("50-x", leaf, [intermediate, root]),
            "certificate 2 is a root, signed by its own key");
    }

    /// <summary>A CA's key-rollover intermediate carries its issuer's name and is signed by the issuer's other key, so
    /// matching names do not make it a root (RFC 5280, 3.2).</summary>
    [Test]
    public void AKeyRolloverIntermediateIsNotARoot()
    {
        var (root, rollover, leaf) = Chain("Operator-Root");
        Assert.That(rollover.Certificate.SubjectName.RawData, Is.EqualTo(rollover.Certificate.IssuerName.RawData));
        using var loaded = Load(TestPki.Files("50-x", leaf, [rollover], root));
        Assert.That(loaded.Intermediates, Has.Count.EqualTo(1));
        AssertRefused(TestPki.Files("50-x", leaf, [rollover, root], root), "certificate 2 is 50-x-ca.pem");
        AssertRefused(TestPki.Files("50-x", leaf, [rollover, root]), "certificate 2 is a root, signed by its own key");
    }

    [TestCase(TestKey.P384)]
    [TestCase(TestKey.Rsa3072)]
    [TestCase(TestKey.Rsa3072Pss)]
    [TestCase(TestKey.MLDsa65)]
    public void ARootOfEachAlgorithmIsToldBySignature(TestKey key)
    {
        if (key == TestKey.MLDsa65 && !MLDsa.IsSupported)
        {
            Assert.Ignore("This runtime's OpenSSL has no ML-DSA.");
        }

        var root = TestPki.Root(key: key);
        var intermediate = TestPki.Intermediate(root, key: key);
        var leaf = TestPki.Leaf(intermediate, EyeLocalhost, key: key == TestKey.MLDsa65 ? TestKey.MLDsa65 : TestKey.P256);
        AssertRefused(TestPki.Files("50-x", leaf, [intermediate, root]), "certificate 2 is a root, signed by its own key");
    }

    /// <summary>Without a -ca.pem, a .cert that ends in a root is refused whatever the root's signature algorithm, one
    /// the self-signature check does not know included: here an algorithm the root names but does not sign with.</summary>
    [Test]
    public void ARootOfAnAlgorithmOutsideTheTableIsRefusedAtTheEnd()
    {
        var root = TestPki.Root("Operator-Root", signatureOid: "1.2.840.10045.4.3.1");
        var intermediate = TestPki.Intermediate(root);
        var leaf = TestPki.Leaf(intermediate, EyeLocalhost);
        AssertRefused(TestPki.Files("50-x", leaf, [intermediate, root]), "certificate 2 is a root");
    }

    /// <summary>A self-signed leaf may be its own -ca.pem: the chain is that one certificate, as openssl verify
    /// counts it.</summary>
    [Test]
    public void ASelfSignedLeafMayBeItsOwnRoot()
    {
        var leaf = TestPki.Leaf(null, EyeLocalhost);
        using var loaded = Load(new Dictionary<string, string>
        {
            ["50-x.cert"] = leaf.CertificatePem,
            ["50-x.key"] = leaf.KeyPem,
            ["50-x-ca.pem"] = leaf.CertificatePem,
        });
        Assert.That(loaded.Root?.Thumbprint, Is.EqualTo(leaf.Certificate.Thumbprint));
    }

    [Test]
    public void ALeafSignedWithAnAlgorithmOutsideTheListIsRefused()
    {
        var root = TestPki.Root();
        AssertRefused(TestPki.Files("50-x", TestPki.Leaf(root, EyeLocalhost, signatureOid: "1.2.840.10045.4.3.1"), root: root),
            "holds a leaf signed with");
    }

    [Test]
    public void WithoutARootTheChainsOtherStatusesStillCount()
    {
        var (_, intermediate, _) = Chain();
        var leaf = TestPki.Leaf(intermediate, EyeLocalhost, change: request =>
            request.CertificateExtensions.Add(new X509Extension(new Oid("1.3.6.1.4.1.99999.1"), [0x05, 0x00], true)));
        AssertRefused(TestPki.Files("50-x", leaf, [intermediate]), "HasNotSupportedCriticalExtension");
    }

    /// <summary>Every certificate of the chain may serve a TLS server: an intermediate restricted to client
    /// authentication does not issue a server's certificate.</summary>
    [Test]
    public void AnIntermediateForClientsAloneIsRefused()
    {
        var root = TestPki.Root("Operator-Root");
        var intermediate = TestPki.Intermediate(root, change: request =>
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.2")], false)));
        AssertRefused(TestPki.Files("50-x", TestPki.Leaf(intermediate, EyeLocalhost), [intermediate], root),
            "does not verify under 50-x-ca.pem");
    }

    [Test]
    public void TheDevelopmentCertificateCoversTheAllowedHosts() =>
        AssertRefused(new Dictionary<string, string>(), "AllowedHosts holds other.localhost",
            new TlsHostPolicy(["atr-eye-dev.localhost", "other.localhost"], "atr-eye-dev.localhost"), development: true);

    // --- The names ---------------------------------------------------------------------------------------------------

    [TestCase("atr-eye.localhost", "atr-eye.localhost", null)]
    [TestCase("ATR-EYE.localhost", "atr-eye.localhost", null)]
    [TestCase("atr-eye.localhost;127.0.0.1;[::1]", "atr-eye.localhost", null)]
    [TestCase("atr-eye.localhost;other.example", "atr-eye.localhost", "AllowedHosts holds other.example, which is not a DNS name")]
    [TestCase("atr-eye.localhost;192.0.2.1", "atr-eye.localhost", "AllowedHosts holds 192.0.2.1, which is not an IP address")]
    [TestCase("*", "atr-eye.localhost", "without a wildcard")]
    [TestCase("*.localhost", "atr-eye.localhost", "without a wildcard")]
    [TestCase("", "atr-eye.localhost", "AllowedHosts is empty")]
    [TestCase("atr-eye.localhost", "other.localhost", "Session:Host is other.localhost")]
    [TestCase("atr-eye.localhost;127.0.0.1", "127.0.0.1", "Session:Host is 127.0.0.1")]
    public void TheAllowedHostsAreNamesOfTheCertificate(string allowed, string sessionHost, string? refusal)
    {
        var root = TestPki.Root();
        var files = TestPki.Files("50-x", TestPki.Leaf(root, EyeLocalhost, ["127.0.0.1", "::1"]), root: root);
        var policy = new TlsHostPolicy(allowed.Split(';', StringSplitOptions.RemoveEmptyEntries), sessionHost);
        if (refusal is null)
        {
            Load(files, policy).Dispose();
        }
        else
        {
            AssertRefused(files, refusal, policy);
        }
    }

    // --- The key's bytes ---------------------------------------------------------------------------------------------

    /// <summary>The loader clears the key's bytes it was given, whether the load passes or fails.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public void TheKeysBytesAreClearedAfterTheLoad(bool passes)
    {
        var (root, intermediate, leaf) = Chain();
        var files = TestPki.Files("50-x", leaf, [intermediate], root);
        if (!passes)
        {
            files["50-x.cert"] = leaf.CertificatePem;
        }

        var read = new List<(string Name, byte[] Bytes)>();
        var tls = new TlsFiles(files.Keys, name =>
        {
            var bytes = Encoding.ASCII.GetBytes(files[name]);
            read.Add((name, bytes));
            return bytes;
        });
        try
        {
            ServerCertificates.Load(tls, Shipped, development: false, Now, HostsSentence).Dispose();
            Assert.That(passes, Is.True);
        }
        catch (InvalidOperationException) when (!passes)
        {
        }

        var key = read.Single(item => item.Name == "50-x.key").Bytes;
        Assert.That(key.All(value => value == 0), Is.True);
    }
}

/// <summary>The TLS files of the credentials directory on disk: the regular <c>tls_</c> files, read on demand.</summary>
[TestFixture]
public sealed class TlsCredentialFilesTests
{
    private string _directory = null!;

    [SetUp]
    public void Create() => _directory = Directory.CreateTempSubdirectory("atr-web-tls-").FullName;

    [TearDown]
    public void Delete() => Directory.Delete(_directory, recursive: true);

    /// <summary>The names only: the sandbox an agent session runs in may class a file named <c>*.key</c> as the
    /// operator's, so this test reads no such file back.</summary>
    [Test]
    public void RegularTlsFilesAloneAreListed()
    {
        File.WriteAllText(Path.Combine(_directory, "tls_50-x.cert"), "a");
        File.WriteAllText(Path.Combine(_directory, "tls_50-x.key"), "b");
        File.WriteAllText(Path.Combine(_directory, "tls_.hidden"), "c");
        File.WriteAllText(Path.Combine(_directory, "TLS_upper.cert"), "d");
        File.WriteAllText(Path.Combine(_directory, "api-keys"), "e");
        File.CreateSymbolicLink(Path.Combine(_directory, "tls_link.cert"), "tls_50-x.cert");
        Directory.CreateDirectory(Path.Combine(_directory, "tls_directory.cert"));
        var files = CredentialFiles.ListTlsFiles(_directory);
        Assert.That(files.Names.Order(StringComparer.Ordinal), Is.EqualTo(new[] { ".hidden", "50-x.cert", "50-x.key" }));
    }

    [Test]
    public void AFileIsReadWhenAskedForAndCapped()
    {
        File.WriteAllText(Path.Combine(_directory, "tls_50-x.cert"), "certificate");
        File.WriteAllBytes(Path.Combine(_directory, "tls_big.cert"), new byte[256 * 1024 + 1]);
        File.WriteAllBytes(Path.Combine(_directory, "tls_full.cert"), new byte[256 * 1024]);
        var files = CredentialFiles.ListTlsFiles(_directory);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(files.Read("50-x.cert"), Is.EqualTo("certificate"u8.ToArray()));
            Assert.That(files.Read("full.cert"), Has.Length.EqualTo(256 * 1024));
            Assert.That(files.Read("absent.cert"), Is.Null);
            var thrown = Assert.Throws<InvalidOperationException>(() => files.Read("big.cert"));
            Assert.That(thrown!.Message, Does.Contain("tls_big.cert is larger than 262144 bytes"));
        }
    }
}
