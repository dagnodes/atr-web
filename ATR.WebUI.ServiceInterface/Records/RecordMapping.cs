using System.Globalization;
using System.Text;
using System.Text.Unicode;
using ATR.WebUI.ServiceModel.Types;

namespace ATR.WebUI.ServiceInterface.Records;

/// <summary>Maps a decoded row of <see cref="RecordStream.Read"/> to its wire form. Throws
/// <see cref="FormatException"/> for a timestamp outside <c>YYYY-MM-DDTHH:MM:SSZ</c> and for an item the framing
/// rejects.</summary>
internal static class RecordMapping
{
    private const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    public static AtrRecordInfo ToInfo(Dictionary<string, byte[]> row)
    {
        var (severity, severityRaw) = ParseSeverity(row["severity"]);
        var operatorBytes = row["operator"];
        return new AtrRecordInfo
        {
            ObservedAt = ParseTimestamp(row["observed-at"]) ?? throw new FormatException("empty observed-at"),
            OccurredAt = ParseTimestamp(row["occurred-at"]),
            Code = Display(row["code"]),
            RecordId = Display(row["record-id"]),
            Severity = severity,
            SeverityRaw = severityRaw,
            Finding = Display(row["finding"]),
            SubjectType = Display(row["subject-type"]),
            // An empty field means "not applicable" (ai-tools-records(5), DESCRIPTION).
            Operator = operatorBytes.Length == 0 ? null : ToRawText(operatorBytes),
            Item = RecordStream.SplitItem(row["item"]).Select(ToRawText).ToList(),
            Subject = ToRawText(row["subject"]),
            Detail = Display(row["detail"]),
        };
    }

    /// <summary>The man page's companion-value rule (COMPATIBILITY): bytes that are not valid UTF-8 travel as base64
    /// beside their lossy text.</summary>
    public static AtrRawText ToRawText(byte[] bytes) => new()
    {
        Text = Display(bytes),
        RawBase64 = Utf8.IsValid(bytes) ? null : Convert.ToBase64String(bytes),
    };

    /// <summary>Decodes UTF-8 for display, each invalid sequence replaced by U+FFFD.</summary>
    public static string Display(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    internal static (AtrSeverity Severity, string? Raw) ParseSeverity(byte[] token) => Display(token) switch
    {
        "ok" => (AtrSeverity.Ok, null),
        "info" => (AtrSeverity.Info, null),
        "attention" => (AtrSeverity.Attention, null),
        "unreadable" => (AtrSeverity.Unreadable, null),
        // ai-tools-records(5), SEVERITY AND EXIT STATUS: an unknown token reads as attention.
        var unknown => (AtrSeverity.Attention, unknown),
    };

    private static DateTimeOffset? ParseTimestamp(byte[] field)
    {
        if (field.Length == 0)
        {
            return null;
        }

        return DateTimeOffset.TryParseExact(Encoding.ASCII.GetString(field), TimestampFormat,
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var value)
            ? value
            : throw new FormatException("timestamp not in YYYY-MM-DDTHH:MM:SSZ");
    }
}
