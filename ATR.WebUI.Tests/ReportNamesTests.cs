using ATR.WebUI.ServiceInterface.Records;
using ATR.WebUI.ServiceModel.Types;

namespace ATR.WebUI.Tests;

[TestFixture]
public sealed class ReportNamesTests
{
    [Test]
    public void TheMapHoldsTheFiveReportsInOverviewOrder()
    {
        Assert.That(ReportNames.All.Select(r => (r.Name, r.Kind)), Is.EqualTo(new[]
        {
            ("layout", AtrReportKind.Records), ("post-upgrade", AtrReportKind.Records), ("assets", AtrReportKind.Records),
            ("status", AtrReportKind.Text), ("audit", AtrReportKind.Text),
        }));
    }

    [Test]
    public void EveryNameFindsItself()
    {
        using (Assert.EnterMultipleScope())
        {
            foreach (var report in ReportNames.All)
            {
                Assert.That(ReportNames.TryFind(report.Name, out var found), Is.True, report.Name);
                Assert.That(found, Is.SameAs(report));
            }
        }
    }

    [TestCase("Layout")]
    [TestCase("post_upgrade")]
    [TestCase("PostUpgrade")]
    [TestCase("layout ")]
    [TestCase("../layout")]
    [TestCase("")]
    [TestCase(null)]
    public void ANameOutsideTheMapIsNotFound(string? name)
    {
        Assert.That(ReportNames.TryFind(name, out var found), Is.False);
        Assert.That(found, Is.Null);
    }
}
