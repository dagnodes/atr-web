using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using ATR.WebUI.ServiceInterface.Access;

namespace ATR.WebUI.Tests;

/// <summary>
/// The credentials directory the test hosts read, as <c>install.sh</c> would write it: <c>api-keys</c> with one key,
/// and <c>session-key</c>. The key and the session key are drawn for each test run, so no key is in the source. The
/// TLS pair every test host presents is drawn in memory too (<see cref="Tls"/>), and a test host reads it in place of
/// the directory's <c>tls_</c> files.
/// </summary>
internal static class TestCredentials
{
    private static readonly List<string> Directories = [];

    /// <summary>The DNS names of <see cref="Tls"/>: the shipped <c>AllowedHosts</c> and <c>Session:Host</c>, the
    /// development name, and <c>localhost</c>, which a test allows as a second name.</summary>
    public static readonly string[] TlsHosts = ["atr.localhost", "atr-dev.localhost", "localhost"];

    /// <summary>The IP addresses of <see cref="Tls"/>, which a test allows as names beside the DNS names.</summary>
    public static readonly string[] TlsAddresses = ["127.0.0.1", "::1"];

    /// <summary>The root of <see cref="Tls"/>, valid from 2020 to 2040: the fake clocks of the tests sit in 2026.</summary>
    public static TestPair TlsRoot { get; } = TestPki.Root("ATR Web Test Root");

    public static TestPair TlsLeaf { get; } = TestPki.Leaf(TlsRoot, TlsHosts, TlsAddresses);

    /// <summary>The generated pair's three files, <c>0-self-signed.cert</c>, <c>.key</c> and <c>-ca.pem</c>.</summary>
    public static TlsFiles Tls { get; } =
        TestPki.TlsFilesOf(TestPki.Files(ServerCertificates.GeneratedBase, TlsLeaf, root: TlsRoot));

    /// <summary>The key every test host accepts; its name in the key file is <c>tests</c>.</summary>
    public static string ApiKey { get; } = NewKey();

    public static byte[] SessionKey { get; } = RandomNumberGenerator.GetBytes(32);

    public static string Directory { get; } = Write(Line("tests", ApiKey) + "\n", SessionKey);

    public static string NewKey() =>
        $"atr.{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}.{Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(48))}";

    public static string PrefixOf(string key) => key.Substring(4, 8);

    /// <summary>What a session token names <paramref name="key"/> by: the first 16 bytes of its SHA-256.</summary>
    public static string IdOf(string key) =>
        Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(key)).AsSpan(0, 16));

    /// <summary>The key file's line for <paramref name="key"/>, without a line end.</summary>
    public static string Line(string name, string key) =>
        $"{name} {PrefixOf(key)} {Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(key)))}";

    /// <summary>Creates a credentials directory; a null argument leaves that file out.</summary>
    public static string Write(string? apiKeys, byte[]? sessionKey)
    {
        var directory = System.IO.Directory.CreateTempSubdirectory("atr-webui-credentials-").FullName;
        lock (Directories)
        {
            Directories.Add(directory);
        }

        if (apiKeys is not null)
        {
            File.WriteAllText(Path.Combine(directory, "api-keys"), apiKeys);
        }

        if (sessionKey is not null)
        {
            File.WriteAllBytes(Path.Combine(directory, "session-key"), sessionKey);
        }

        return directory;
    }

    public static void DeleteAll()
    {
        lock (Directories)
        {
            foreach (var directory in Directories)
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }

            Directories.Clear();
        }
    }
}

/// <summary>Removes the credential directories when the run ends.</summary>
[SetUpFixture]
public sealed class TestCredentialsCleanup
{
    [OneTimeTearDown]
    public void Delete() => TestCredentials.DeleteAll();
}
