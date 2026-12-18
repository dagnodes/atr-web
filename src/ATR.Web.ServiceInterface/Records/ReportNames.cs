using System.Diagnostics.CodeAnalysis;
using ATR.Web.ServiceModel.Types;

namespace ATR.Web.ServiceInterface.Records;

/// <summary>One report the snapshot collector saves. <see cref="Name"/> is the route segment, the <c>name</c> value
/// on the wire, the name of the report's directory under <c>reports/</c> and the stem of its files in a capture.</summary>
public sealed record ReportDefinition(string Name, AtrReportKind Kind);

/// <summary>The report identifiers, mapped by hand so that a rename of a C# member cannot change the wire.</summary>
public static class ReportNames
{
    /// <summary>Every report, in the order the overview lists them.</summary>
    public static IReadOnlyList<ReportDefinition> All { get; } =
    [
        new("layout", AtrReportKind.Records),
        new("post-upgrade", AtrReportKind.Records),
        new("assets", AtrReportKind.Records),
        new("status", AtrReportKind.Text),
        new("audit", AtrReportKind.Text),
    ];

    /// <summary>Finds a report by its exact, case-sensitive identifier.</summary>
    public static bool TryFind(string? name, [NotNullWhen(true)] out ReportDefinition? definition)
    {
        definition = All.FirstOrDefault(report => string.Equals(report.Name, name, StringComparison.Ordinal));
        return definition is not null;
    }
}
