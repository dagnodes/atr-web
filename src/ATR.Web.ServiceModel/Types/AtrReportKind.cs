namespace ATR.Web.ServiceModel.Types;

/// <summary>How a report's standard output is read. No member is zero, so a value that was never assigned names
/// none of them.</summary>
public enum AtrReportKind
{
    /// <summary>A record stream of <c>ai-tools-records(5)</c>.</summary>
    Records = 1,

    /// <summary>A page for a person, served as text.</summary>
    Text = 2,
}
