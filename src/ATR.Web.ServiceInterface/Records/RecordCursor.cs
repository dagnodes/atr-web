using System.Text.Json;
using System.Text.Json.Serialization;
using ATR.Web.Platform.Paging;
using ATR.Web.ServiceModel.Types;

namespace ATR.Web.ServiceInterface.Records;

/// <summary>Where the next page of one records walk starts: the report, the run it reads and the index of its first
/// record, under the severity filter the walk began with.</summary>
public sealed record RecordCursor(string Report, string SnapshotId, int Position, AtrSeverity? Severity);

/// <summary>
/// Writes and reads the payload of the <c>cursor</c> of <c>/api/reports/{report}/records</c>: the JSON of a
/// <see cref="RecordCursor"/>, which a <see cref="CursorCodec"/> of this signer's own signs and checks. The JSON is
/// parsed only after the signature matches, and each field is checked again after that, so a cursor is accepted
/// only in a form this process wrote.
/// </summary>
public sealed class CursorSigner
{
    private const int Version = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
    };

    private readonly CursorCodec _codec;

    public CursorSigner()
        : this(new CursorCodec())
    {
    }

    /// <summary>A signer over a codec with a fixed key, for tests that sign a payload of their own.</summary>
    internal CursorSigner(CursorCodec codec) => _codec = codec;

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
        return _codec.Encode(payload);
    }

    /// <summary>Returns the cursor <paramref name="text"/> encodes, or null for one that is too long, malformed,
    /// signed by another key or holds a field outside its form.</summary>
    public RecordCursor? TryDecode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_codec.TryDecode(text) is not { } bytes)
        {
            return null;
        }

        CursorPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<CursorPayload>(bytes, SerializerOptions);
        }
        catch (JsonException)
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

    /// <summary>Short member names keep a cursor well under <see cref="CursorCodec.MaxLength"/>.</summary>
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
