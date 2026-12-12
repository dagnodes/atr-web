using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace ATR.WebUI.ServiceInterface.Access;

/// <summary>One line of the key file: the name the operator revokes it by, the prefix a log line names it by, and
/// the SHA-256 of the whole key.</summary>
public sealed class ApiKeyEntry
{
    internal ApiKeyEntry(string name, string prefix, byte[] hash)
    {
        Name = name;
        Prefix = prefix;
        Hash = hash;
        Id = Base64Url.EncodeToString(hash.AsSpan(0, 16));
    }

    public string Name { get; }

    public string Prefix { get; }

    /// <summary>
    /// What a session token names its key by: the first 128 bits of the key's SHA-256. A prefix is 32 bits and
    /// <c>install.sh</c> keeps it unique among the keys of the file at that moment, so a later key can take the prefix
    /// of a removed one; a token bound to the prefix alone would then be accepted again.
    /// </summary>
    public string Id { get; }

    internal byte[] Hash { get; }
}

/// <summary>
/// The API keys the service accepts, as <c>install.sh</c> writes them: one <c>name prefix sha256</c> line per key,
/// where a key is <c>atr.&lt;prefix&gt;.&lt;secret&gt;</c>, the prefix 8 lowercase hexadecimal digits and the secret
/// 48 random bytes in base64url. The file holds hashes alone, so reading it does not yield a key. A key carries 384
/// random bits, more than a search covers, so the hash is an unsalted SHA-256 and not a slow one. The file is read
/// once, at start: removing a line and restarting the service revokes that key.
/// </summary>
public sealed class ApiKeyStore
{
    /// <summary>The length of every key: <c>atr.</c>, the prefix, a dot and the secret.</summary>
    public const int KeyLength = 4 + PrefixLength + 1 + SecretLength;

    private const string Scheme = "atr.";
    private const int PrefixLength = 8;
    private const int SecretLength = 64;
    private const int MaxNameLength = 64;

    private static readonly SearchValues<char> Base64UrlAlphabet =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_");

    private static readonly SearchValues<char> NameAlphabet =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789._@-");

    private static readonly SearchValues<char> LowerHex = SearchValues.Create("0123456789abcdef");

    // Compared against when the prefix is unknown, so that a lookup takes the same steps either way.
    private static readonly byte[] NoHash = new byte[SHA256.HashSizeInBytes];

    private readonly Dictionary<string, ApiKeyEntry> _byPrefix;

    private ApiKeyStore(Dictionary<string, ApiKeyEntry> byPrefix) => _byPrefix = byPrefix;

    /// <summary>The keys in file order.</summary>
    public IReadOnlyCollection<ApiKeyEntry> Entries => _byPrefix.Values;

    /// <summary>
    /// Reads the key file's text. An empty line and a line that starts with <c>#</c> are skipped; every other line
    /// is three fields separated by one space. Throws <see cref="FormatException"/>, naming the line by number and
    /// never by content, for a line outside that form, a name or a prefix given twice, and a file without a key.
    /// </summary>
    public static ApiKeyStore Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var byPrefix = new Dictionary<string, ApiKeyEntry>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var number = 0;
        foreach (var line in text.Split('\n'))
        {
            number++;
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var fields = line.Split(' ');
            if (fields.Length != 3 || !IsName(fields[0]) || !IsLowerHex(fields[1], PrefixLength)
                || !IsLowerHex(fields[2], 2 * SHA256.HashSizeInBytes))
            {
                throw new FormatException(
                    $"Line {number} of the API key file is not 'name prefix sha256' (docs/plan.md, Local access control).");
            }

            if (!names.Add(fields[0]) || !byPrefix.TryAdd(fields[1],
                    new ApiKeyEntry(fields[0], fields[1], Convert.FromHexString(fields[2]))))
            {
                throw new FormatException($"Line {number} of the API key file repeats a name or a prefix.");
            }
        }

        return byPrefix.Count > 0
            ? new ApiKeyStore(byPrefix)
            : throw new FormatException("The API key file does not hold a key.");
    }

    /// <summary>Returns the entry <paramref name="presented"/> is the key of, or null. The hashes are compared in
    /// fixed time, and a key with an unknown prefix is hashed and compared as a known one is.</summary>
    public ApiKeyEntry? Find(string? presented)
    {
        if (PrefixOf(presented) is not { } prefix)
        {
            return null;
        }

        var known = _byPrefix.TryGetValue(prefix, out var entry);
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.ASCII.GetBytes(presented!), hash);
        return CryptographicOperations.FixedTimeEquals(hash, known ? entry!.Hash : NoHash) && known ? entry : null;
    }

    /// <summary>The entry with this prefix, or null. It finds the line a prefix names; whether a session token
    /// belongs to that line's key is the comparison of <see cref="ApiKeyEntry.Id"/>.</summary>
    public ApiKeyEntry? FindByPrefix(string prefix) => _byPrefix.GetValueOrDefault(prefix);

    /// <summary>The prefix of a key in the form <see cref="ApiKeyStore"/> states, or null for any other text. The prefix is the one part of
    /// a presented key that a log line may hold.</summary>
    public static string? PrefixOf(string? presented)
    {
        if (presented is null || presented.Length != KeyLength
            || !presented.StartsWith(Scheme, StringComparison.Ordinal)
            || presented[Scheme.Length + PrefixLength] != '.')
        {
            return null;
        }

        var prefix = presented.Substring(Scheme.Length, PrefixLength);
        var secret = presented.AsSpan(Scheme.Length + PrefixLength + 1);
        return IsLowerHex(prefix, PrefixLength) && !secret.ContainsAnyExcept(Base64UrlAlphabet) ? prefix : null;
    }

    private static bool IsName(string text) =>
        text.Length is > 0 and <= MaxNameLength && !text.AsSpan().ContainsAnyExcept(NameAlphabet);

    private static bool IsLowerHex(string text, int length) =>
        text.Length == length && !text.AsSpan().ContainsAnyExcept(LowerHex);
}
