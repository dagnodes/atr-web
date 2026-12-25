using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using ATR.Web.Platform.Paging;
using ATR.Web.ServiceModel.Types;

namespace ATR.Web.ServiceInterface.Records;

/// <summary>Where the next page of one records walk starts: the report and the id of the capture it reads, which name
/// the capture together, and the index of its first record, under the severity filter the walk began with.</summary>
public sealed record RecordCursor(string Report, string SnapshotId, int Position, AtrRecordSeverity? Severity);

/// <summary>
/// Writes and reads the payload of the <c>cursor</c> of <c>/api/reports/{report}/records</c>: the JSON of a
/// <see cref="RecordCursor"/>, which a <see cref="CursorCodec"/> of this codec's own signs and checks. The JSON is
/// parsed only after the signature matches, and each field is checked again after that, so a cursor is accepted
/// only in a form this process wrote.
/// </summary>
public sealed class RecordCursorCodec
{
    private const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
    };

    private readonly CursorCodec _codec;

    public RecordCursorCodec()
        : this(new CursorCodec())
    {
    }

    /// <summary>Over a codec with a fixed key, for tests that sign a payload of their own.</summary>
    internal RecordCursorCodec(CursorCodec codec) => _codec = codec;

    public string Encode(RecordCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new CursorPayload
        {
            Version = CurrentVersion,
            Report = cursor.Report,
            SnapshotId = cursor.SnapshotId,
            Position = cursor.Position,
            Severity = cursor.Severity is { } severity ? AtrRecordSeverities.Token(severity) : null,
        }, SerializerOptions);
        return _codec.Encode(payload);
    }

    /// <summary>Reads the cursor <paramref name="text"/> encodes. False for one that is too long, malformed, signed by
    /// another key or holds a field outside its form.</summary>
    public bool TryDecode(string text, [NotNullWhen(true)] out RecordCursor? cursor)
    {
        ArgumentNullException.ThrowIfNull(text);
        cursor = null;
        if (!_codec.TryDecode(text, out var bytes))
        {
            return false;
        }

        CursorPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<CursorPayload>(bytes, SerializerOptions);
        }
        catch (JsonException)
        {
            return false;
        }

        if (payload is not { Version: CurrentVersion, Report: { } report, SnapshotId: { } snapshotId, Position: >= 0 }
            || !ReportNames.TryFind(report, out _)
            || !SnapshotIds.IsValid(snapshotId))
        {
            return false;
        }

        AtrRecordSeverity? severity = null;
        if (payload.Severity is not null)
        {
            if (!AtrRecordSeverities.TryParse(payload.Severity, out var parsed))
            {
                return false;
            }

            severity = parsed;
        }

        cursor = new RecordCursor(report, snapshotId, payload.Position, severity);
        return true;
    }

    /// <summary>The JSON's member names are one letter each, which keeps a cursor well under
    /// <see cref="CursorCodec.MaxLength"/>.</summary>
    private sealed class CursorPayload
    {
        [JsonPropertyName("v")]
        public int Version { get; set; }

        [JsonPropertyName("r")]
        public string? Report { get; set; }

        [JsonPropertyName("s")]
        public string? SnapshotId { get; set; }

        [JsonPropertyName("p")]
        public int Position { get; set; }

        [JsonPropertyName("f")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Severity { get; set; }
    }
}
