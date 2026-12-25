using System.Globalization;
using System.Text;
using System.Text.Unicode;
using ATR.Web.ServiceModel.Types;
using DagNodes.ATR.Contracts.Records;

namespace ATR.Web.ServiceInterface.Records;

/// <summary>Maps a decoded row of <see cref="RecordStream.Read"/> to its wire form. Throws
/// <see cref="FormatException"/> for a timestamp outside <c>YYYY-MM-DDTHH:MM:SSZ</c> and for an item the framing
/// rejects.</summary>
internal static class RecordMapping
{
    private const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    /// <summary>The record, and the severity its row has in the stream, which the exit fold reads. The row's
    /// field is read here alone, so the record, the token it keeps and the fold describe one reading: a token
    /// outside the stream's severities reads as attention and is kept as <see cref="AtrRecord.SeverityRaw"/>, for the
    /// client to show what the row was folded from.</summary>
    public static (AtrRecord Record, RecordSeverity Severity) ToRecord(Dictionary<string, byte[]> row)
    {
        var severityField = row["severity"];
        var isNamed = RecordSeverities.TryParse(severityField, out _);
        var severity = RecordSeverities.FromField(severityField);
        var operatorBytes = row["operator"];
        var record = new AtrRecord
        {
            ObservedAt = ParseTimestamp(row["observed-at"]),
            OccurredAt = ParseOptionalTimestamp(row["occurred-at"]),
            Code = Display(row["code"]),
            RecordId = Display(row["record-id"]),
            Severity = AtrRecordSeverities.From(severity),
            SeverityRaw = isNamed ? null : Display(severityField),
            Finding = Display(row["finding"]),
            SubjectType = Display(row["subject-type"]),
            // An empty field means "not applicable" (ai-tools-records(5), DESCRIPTION).
            Operator = operatorBytes.Length == 0 ? null : ToRawText(operatorBytes),
            Item = RecordStream.SplitItem(row["item"]).Select(component => ToRawText(component)).ToList(),
            Subject = ToRawText(row["subject"]),
            Detail = Display(row["detail"]),
        };
        return (record, severity);
    }

    /// <summary>The man page's companion-value rule (COMPATIBILITY): bytes that are not valid UTF-8 travel as base64
    /// beside their lossy text.</summary>
    public static AtrRawText ToRawText(ReadOnlySpan<byte> bytes) => new()
    {
        Text = Display(bytes),
        RawBase64 = Utf8.IsValid(bytes) ? null : Convert.ToBase64String(bytes),
    };

    /// <summary>Decodes UTF-8 for display, each invalid sequence replaced by U+FFFD.</summary>
    public static string Display(ReadOnlySpan<byte> bytes) => Encoding.UTF8.GetString(bytes);

    /// <summary>The time a required field states. Throws <see cref="FormatException"/> for a field in another form,
    /// and for an empty one.</summary>
    private static DateTimeOffset ParseTimestamp(ReadOnlySpan<byte> field) =>
        DateTimeOffset.TryParseExact(Encoding.ASCII.GetString(field), TimestampFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value)
            ? value
            : throw new FormatException("timestamp not in YYYY-MM-DDTHH:MM:SSZ");

    /// <summary>The time an optional field states, or null for an empty field, which states none. Throws
    /// <see cref="FormatException"/> for a field in another form.</summary>
    private static DateTimeOffset? ParseOptionalTimestamp(ReadOnlySpan<byte> field) =>
        field.IsEmpty ? null : ParseTimestamp(field);
}
