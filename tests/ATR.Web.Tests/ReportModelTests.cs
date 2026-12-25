using System.Reflection;
using ATR.Web.ServiceInterface.Endpoints;
using ATR.Web.ServiceInterface.Records;
using ATR.Web.ServiceModel.Types;

namespace ATR.Web.Tests;

/// <summary>A report's detail is its summary and more. The model has no base class to say so, so the two classes
/// are compared: a property added to the summary is added to the detail, and the mapping gives both the same
/// value.</summary>
[TestFixture]
[Category("Contract")]
public sealed class ReportModelTests
{
    private static readonly PropertyInfo[] SummaryProperties = typeof(AtrReportSummary).GetProperties();

    [Test]
    public void TheDetailHoldsEveryPropertyOfTheSummaryWithItsTypeInItsOrder()
    {
        var detail = typeof(AtrReportDetail).GetProperties().Select(property => (property.Name, property.PropertyType)).ToList();
        var summary = SummaryProperties.Select(property => (property.Name, property.PropertyType)).ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(detail.Take(summary.Count), Is.EqualTo(summary));
            Assert.That(detail.Skip(summary.Count).Select(property => property.Name),
                Is.EqualTo(new[] { "Command", "Stderr", "Text" }), "what the single-report endpoint alone serves");
            foreach (var property in SummaryProperties)
            {
                Assert.That(IsRequired(typeof(AtrReportDetail).GetProperty(property.Name)!), Is.EqualTo(IsRequired(property)),
                    $"{property.Name} is required in both or in neither");
            }
        }

        static bool IsRequired(PropertyInfo property) =>
            property.GetCustomAttribute<System.Runtime.CompilerServices.RequiredMemberAttribute>() is not null;
    }

    [Test]
    public void TheMappingGivesTheDetailTheSummarysValues()
    {
        var collectedAt = new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
        var counts = new AtrRecordSeverityCounts { Ok = 3, Info = 2, Attention = 1, Unreadable = 0 };
        var reading = new ReportReading(ReportNames.All[0], "20261105T120000Z",
            new ReportOutcome(AtrReportVerdict.Attention, AtrSnapshotErrorCode.TimedOut, counts), 4, collectedAt,
            "ai-tools-admin 1.42.0", [], null, "stderr", "command");
        var now = collectedAt.AddHours(2);
        var summary = ReportMapping.ToSummary(reading, now, TimeSpan.FromHours(1));
        var detail = ReportMapping.ToDetail(reading, now, TimeSpan.FromHours(1));
        using (Assert.EnterMultipleScope())
        {
            foreach (var property in SummaryProperties)
            {
                var value = property.GetValue(summary);
                Assert.That(value, Is.Not.Null.And.Not.EqualTo(false), $"{property.Name} is set in the reading");
                Assert.That(typeof(AtrReportDetail).GetProperty(property.Name)!.GetValue(detail), Is.EqualTo(value), property.Name);
            }
        }
    }
}
