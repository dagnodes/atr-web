namespace ATR.WebUI.ServiceModel.Types;

/// <summary>How a report's standard output is read.</summary>
public enum ReportKind
{
    /// <summary>A record stream of <c>ai-tools-records(5)</c>.</summary>
    Records,

    /// <summary>A page for a person, served as text.</summary>
    Text,
}
