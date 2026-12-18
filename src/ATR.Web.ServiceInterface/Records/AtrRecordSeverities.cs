using ATR.Web.ServiceModel.Types;
using DagNodes.ATR.Contracts.Records;

namespace ATR.Web.ServiceInterface.Records;

/// <summary>The API's severities: the one a severity of the record stream maps to, and the token the
/// <c>severity</c> parameter and the cursor spell each with, which is the stream's own. The JSON of a response
/// writes the same tokens through the enum's naming policy, which <c>SeverityTokenTests</c> holds to these.</summary>
internal static class AtrRecordSeverities
{
    /// <summary>The tokens as a validation message lists them.</summary>
    public const string TokenList = "ok, info, attention, unreadable";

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
        AtrRecordSeverity.Ok => "ok",
        AtrRecordSeverity.Info => "info",
        AtrRecordSeverity.Attention => "attention",
        AtrRecordSeverity.Unreadable => "unreadable",
        _ => throw new ArgumentOutOfRangeException(nameof(severity), severity, "Not a severity of a record."),
    };

    /// <summary>The severity an exact, case-sensitive token names, or null.</summary>
    public static AtrRecordSeverity? TryParse(string token) => token switch
    {
        "ok" => AtrRecordSeverity.Ok,
        "info" => AtrRecordSeverity.Info,
        "attention" => AtrRecordSeverity.Attention,
        "unreadable" => AtrRecordSeverity.Unreadable,
        _ => null,
    };
}
