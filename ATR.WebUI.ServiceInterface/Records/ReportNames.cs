using System.Diagnostics.CodeAnalysis;
using ATR.WebUI.ServiceModel.Types;

namespace ATR.WebUI.ServiceInterface.Records;

/// <summary>One report the snapshot collector saves. <see cref="Name"/> is the route segment, the <c>name</c> value
/// on the wire and the stem of the report's files in a run directory.</summary>
public sealed record ReportDefinition(string Name, ReportKind Kind);

/// <summary>The report identifiers, mapped by hand so that a rename of a C# member cannot change the wire.</summary>
public static class ReportNames
{
    /// <summary>Every report, in the order the overview lists them.</summary>
    public static IReadOnlyList<ReportDefinition> All { get; } =
    [
        new("layout", ReportKind.Records),
        new("post-upgrade", ReportKind.Records),
        new("assets", ReportKind.Records),
        new("status", ReportKind.Text),
        new("audit", ReportKind.Text),
    ];

    /// <summary>Finds a report by its exact, case-sensitive identifier.</summary>
    public static bool TryFind(string? name, [NotNullWhen(true)] out ReportDefinition? definition)
    {
        definition = All.FirstOrDefault(report => string.Equals(report.Name, name, StringComparison.Ordinal));
        return definition is not null;
    }
}
