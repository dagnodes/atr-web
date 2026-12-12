using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace ATR.WebUI.Tests;

/// <summary>
/// The credentials directory the test hosts read, as <c>install.sh</c> would write it: <c>api-keys</c> with one key,
/// and <c>session-key</c>. The key and the session key are drawn for each test run, so no key is in the source.
/// </summary>
internal static class TestCredentials
{
    private static readonly List<string> Directories = [];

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
