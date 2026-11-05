using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using ATR.WebUI.ServiceModel.Types;

namespace ATR.WebUI.ServiceInterface.Records;

/// <summary>Where the next page of one records walk starts: the report, the run it reads and the index of its first
/// record, under the severity filter the walk began with.</summary>
public sealed record RecordCursor(string Report, string SnapshotId, int Position, AtrSeverity? Severity);

/// <summary>
/// Writes and checks the opaque <c>cursor</c> of <c>/api/reports/{report}/records</c>:
/// <c>base64url(json) "." base64url(HMAC-SHA256(json))</c>. The key is 32 random bytes drawn when the process
/// starts and held in memory alone, so there is no secret to provision, and a restart turns every outstanding cursor
/// into a rejected one. The JSON is parsed only after the signature matches, and each field is checked again after
/// that, so a cursor is accepted only in a form this process wrote.
/// </summary>
public sealed class CursorSigner
{
    /// <summary>The longest cursor accepted; checked before any decoding.</summary>
    public const int MaxLength = 256;

    private const int Version = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
    };

    private readonly byte[] _key;

    public CursorSigner()
        : this(RandomNumberGenerator.GetBytes(32))
    {
    }

    /// <summary>A signer with a fixed key, for tests that sign a payload of their own.</summary>
    internal CursorSigner(byte[] key) => _key = key;

    public string Encode(RecordCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new CursorPayload
        {
            V = Version,
            R = cursor.Report,
            S = cursor.SnapshotId,
            P = cursor.Position,
            F = cursor.Severity is { } severity ? SeverityToken(severity) : null,
        }, SerializerOptions);
        return Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(HMACSHA256.HashData(_key, payload));
    }

    /// <summary>Returns the cursor <paramref name="text"/> encodes, or null for one that is too long, malformed,
    /// signed by another key or holds a field outside its form.</summary>
    public RecordCursor? TryDecode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        if (text.Length > MaxLength || dot < 1 || dot == text.Length - 1)
        {
            return null;
        }

        CursorPayload? payload;
        try
        {
            var bytes = Base64Url.DecodeFromChars(text.AsSpan(0, dot));
            var signature = Base64Url.DecodeFromChars(text.AsSpan(dot + 1));
            if (!CryptographicOperations.FixedTimeEquals(signature, HMACSHA256.HashData(_key, bytes)))
            {
                return null;
            }

            payload = JsonSerializer.Deserialize<CursorPayload>(bytes, SerializerOptions);
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return null;
        }

        if (payload is not { V: Version, R: { } report, S: { } snapshotId, P: >= 0 }
            || !ReportNames.TryFind(report, out _)
            || !SnapshotReader.IsRunId(snapshotId))
        {
            return null;
        }

        AtrSeverity? severity = null;
        if (payload.F is not null)
        {
            if (TryParseSeverity(payload.F) is not { } parsed)
            {
                return null;
            }

            severity = parsed;
        }

        return new RecordCursor(report, snapshotId, payload.P, severity);
    }

    /// <summary>The wire token of a severity, as the record stream and the <c>severity</c> parameter spell it.</summary>
    public static string SeverityToken(AtrSeverity severity) => severity switch
    {
        AtrSeverity.Ok => "ok",
        AtrSeverity.Info => "info",
        AtrSeverity.Attention => "attention",
        AtrSeverity.Unreadable => "unreadable",
        _ => throw new ArgumentOutOfRangeException(nameof(severity)),
    };

    /// <summary>Parses an exact, case-sensitive severity token.</summary>
    public static AtrSeverity? TryParseSeverity(string token) => token switch
    {
        "ok" => AtrSeverity.Ok,
        "info" => AtrSeverity.Info,
        "attention" => AtrSeverity.Attention,
        "unreadable" => AtrSeverity.Unreadable,
        _ => null,
    };

    /// <summary>Short member names keep a cursor well under <see cref="MaxLength"/>.</summary>
    private sealed class CursorPayload
    {
        [JsonPropertyName("v")]
        public int V { get; set; }

        [JsonPropertyName("r")]
        public string? R { get; set; }

        [JsonPropertyName("s")]
        public string? S { get; set; }

        [JsonPropertyName("p")]
        public int P { get; set; }

        [JsonPropertyName("f")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? F { get; set; }
    }
}
