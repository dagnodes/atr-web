using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ATR.Web.Platform.Access;

/// <summary>What a session token states: the key that signed in, by its prefix and by its
/// <see cref="ApiKeyEntry.Id"/>, when it signed in, and when this token was issued, which is the sign-in time for
/// the first token of a session and the renewal time for a later one. Both times are whole seconds.</summary>
public sealed record SessionTicket(string KeyPrefix, string KeyId, DateTimeOffset SignedInAt, DateTimeOffset IssuedAt);

/// <summary>
/// Writes and checks the value of the session cookie: <c>base64url(json) "." base64url(HMAC-SHA256(label + json))</c>
/// under the session key, which <c>install.sh</c> creates and the unit passes as a credential. The key outlives the
/// process, so a restart does not sign a browser out; replacing the file does. The label keeps a signature made
/// here from being one for any other use of the key. The JSON is parsed only after the signature matches. A token
/// does not hold a secret: the cookie is the secret, as a whole.
/// </summary>
public sealed class SessionTokens
{
    /// <summary>The shortest session key accepted: the output size of the HMAC.</summary>
    public const int MinimumKeyLength = 32;

    /// <summary>The longest token accepted; checked before any decoding.</summary>
    public const int MaxLength = 256;

    private const int Version = 1;

    // 9999-12-31T23:59:59Z, the last second DateTimeOffset holds.
    private const long MaxUnixSeconds = 253_402_300_799;

    private static readonly byte[] Label = "atr-webui session v1\n"u8.ToArray();

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
    };

    private readonly byte[] _key;

    public SessionTokens(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length < MinimumKeyLength)
        {
            throw new ArgumentException($"The session key is shorter than {MinimumKeyLength} bytes.", nameof(key));
        }

        _key = key;
    }

    public string Write(SessionTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new Payload
        {
            V = Version,
            K = ticket.KeyPrefix,
            H = ticket.KeyId,
            I = ticket.SignedInAt.ToUnixTimeSeconds(),
            T = ticket.IssuedAt.ToUnixTimeSeconds(),
        }, SerializerOptions);
        return Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(Sign(payload));
    }

    /// <summary>Reads the ticket <paramref name="token"/> states. False for a token that is too long, malformed, signed
    /// by another key or holds a field outside its form, whose ticket is not handed out. Whether the ticket's key is still in the key file and
    /// whether the ticket is inside its lifetime are the caller's checks.</summary>
    public bool TryRead([NotNullWhen(true)] string? token, [NotNullWhen(true)] out SessionTicket? ticket)
    {
        ticket = null;
        if (token is null)
        {
            return false;
        }

        var dot = token.IndexOf('.', StringComparison.Ordinal);
        if (token.Length > MaxLength || dot < 1 || dot == token.Length - 1)
        {
            return false;
        }

        Payload? payload;
        try
        {
            var bytes = Base64Url.DecodeFromChars(token.AsSpan(0, dot));
            var signature = Base64Url.DecodeFromChars(token.AsSpan(dot + 1));
            if (!CryptographicOperations.FixedTimeEquals(signature, Sign(bytes)))
            {
                return false;
            }

            payload = JsonSerializer.Deserialize<Payload>(bytes, SerializerOptions);
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return false;
        }

        // The bounds keep FromUnixTimeSeconds inside DateTimeOffset's range.
        if (payload is not
            {
                V: Version, K: { } prefix, H: { } keyId, I: >= 0 and <= MaxUnixSeconds, T: >= 0 and <= MaxUnixSeconds,
            }
            || payload.I > payload.T)
        {
            return false;
        }

        ticket = new SessionTicket(prefix, keyId, DateTimeOffset.FromUnixTimeSeconds(payload.I),
            DateTimeOffset.FromUnixTimeSeconds(payload.T));
        return true;
    }

    private byte[] Sign(ReadOnlySpan<byte> payload)
    {
        byte[] labelled = [.. Label, .. payload];
        return HMACSHA256.HashData(_key, labelled);
    }

    private sealed class Payload
    {
        [JsonPropertyName("v")]
        public int V { get; set; }

        [JsonPropertyName("k")]
        public string? K { get; set; }

        [JsonPropertyName("h")]
        public string? H { get; set; }

        [JsonPropertyName("i")]
        public long I { get; set; }

        [JsonPropertyName("t")]
        public long T { get; set; }
    }
}
