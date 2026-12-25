using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace ATR.Web.Platform.Paging;

/// <summary>
/// Writes and checks the opaque <c>cursor</c> of a paged list:
/// <c>base64url(payload) "." base64url(HMAC-SHA256(payload))</c>. The payload is the feature's own, and its bytes
/// are returned only after the signature matches, so a feature reads a payload only in a form this process wrote;
/// it checks each field again after that. The key is 32 random bytes drawn when the codec is created and held in
/// memory alone, so there is no secret to provision, and a restart turns every outstanding cursor into a rejected
/// one. A feature creates a codec of its own, so one feature does not accept another's cursor.
/// <para>
/// A payload is from 1 to <see cref="MaxPayloadLength"/> bytes. <see cref="Encode"/> throws for any other, so the
/// codec issues no cursor that <see cref="TryDecode"/> would refuse: a <c>nextCursor</c> a client was given reads
/// back on its next request.
/// </para>
/// </summary>
public sealed class CursorCodec
{
    /// <summary>The longest cursor accepted; checked before any decoding.</summary>
    public const int MaxLength = 256;

    /// <summary>The longest payload whose cursor is within <see cref="MaxLength"/>: the signature and the dot take
    /// 44 characters, and base64url writes 159 bytes as the 212 that remain.</summary>
    public const int MaxPayloadLength = 159;

    private readonly byte[] _key;

    public CursorCodec()
        : this(RandomNumberGenerator.GetBytes(32))
    {
    }

    /// <summary>A codec with a fixed key, for tests that sign a payload of their own.</summary>
    internal CursorCodec(byte[] key) => _key = key;

    /// <summary>Returns the cursor that carries <paramref name="payload"/>. Throws
    /// <see cref="ArgumentException"/> for an empty payload or one over <see cref="MaxPayloadLength"/> bytes, which
    /// is a defect of the feature that built it: the cursor would be refused when it comes back.</summary>
    public string Encode(ReadOnlySpan<byte> payload)
    {
        if (payload.Length is 0 or > MaxPayloadLength)
        {
            throw new ArgumentException(
                $"A cursor's payload is from 1 to {MaxPayloadLength} bytes; this one is {payload.Length}.",
                nameof(payload));
        }

        return Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(HMACSHA256.HashData(_key, payload));
    }

    /// <summary>Reads the payload <paramref name="text"/> carries. False for a cursor that is too long, malformed or
    /// signed by another key, whose payload is not handed out.</summary>
    public bool TryDecode(string text, [NotNullWhen(true)] out byte[]? payload)
    {
        ArgumentNullException.ThrowIfNull(text);
        payload = null;
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        if (text.Length > MaxLength || dot < 1 || dot == text.Length - 1)
        {
            return false;
        }

        try
        {
            var decoded = Base64Url.DecodeFromChars(text.AsSpan(0, dot));
            var signature = Base64Url.DecodeFromChars(text.AsSpan(dot + 1));
            if (!CryptographicOperations.FixedTimeEquals(signature, HMACSHA256.HashData(_key, decoded)))
            {
                return false;
            }

            payload = decoded;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
