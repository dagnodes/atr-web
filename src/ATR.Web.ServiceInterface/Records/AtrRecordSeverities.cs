using ATR.Web.ServiceModel.Types;
using DagNodes.ATR.Contracts.Records;

namespace ATR.Web.ServiceInterface.Records;

/// <summary>The API's severities: the one a severity of the record stream maps to, and the token the
/// <c>severity</c> parameter and the cursor spell each with, which is the member's name. The stream has tokens of its
/// own, in lower case, which its decoder reads and <see cref="From"/> maps. The JSON of a response writes the member's
/// name through the serializer, which <c>SeverityTokenTests</c> holds to the token here.</summary>
internal static class AtrRecordSeverities
{
    /// <summary>The tokens as a validation message lists them.</summary>
    public const string TokenList = "Ok, Info, Attention, Unreadable";

    /// <summary>The API's name for a severity of the record stream.</summary>
    public static AtrRecordSeverity From(RecordSeverity severity) => severity switch
    {
        RecordSeverity.Ok => AtrRecordSeverity.Ok,
        RecordSeverity.Info => AtrRecordSeverity.Info,
        RecordSeverity.Attention => AtrRecordSeverity.Attention,
        RecordSeverity.Unreadable => AtrRecordSeverity.Unreadable,
        // Zero, which no member holds, and any other value that does not name a severity.
        _ => throw new ArgumentOutOfRangeException(nameof(severity), severity, "Not a severity of a record."),
    };

    /// <summary>The token of a severity.</summary>
    public static string Token(AtrRecordSeverity severity) => severity switch
    {
        AtrRecordSeverity.Ok => nameof(AtrRecordSeverity.Ok),
        AtrRecordSeverity.Info => nameof(AtrRecordSeverity.Info),
        AtrRecordSeverity.Attention => nameof(AtrRecordSeverity.Attention),
        AtrRecordSeverity.Unreadable => nameof(AtrRecordSeverity.Unreadable),
        _ => throw new ArgumentOutOfRangeException(nameof(severity), severity, "Not a severity of a record."),
    };

    /// <summary>The severity a token names in any case, or null. <c>Enum.TryParse</c> is not used: it also reads
    /// a number, and names joined by a comma as the OR of their numbers.</summary>
    public static AtrRecordSeverity? TryParse(string token)
    {
        foreach (var severity in Enum.GetValues<AtrRecordSeverity>())
        {
            if (string.Equals(Token(severity), token, StringComparison.OrdinalIgnoreCase))
            {
                return severity;
            }
        }

        return null;
    }
}
