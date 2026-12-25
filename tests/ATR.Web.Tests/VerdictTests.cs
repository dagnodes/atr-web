using ATR.Web.ServiceInterface.Records;
using ATR.Web.ServiceModel.Types;
using DagNodes.ATR.Contracts.Records;

namespace ATR.Web.Tests;

[TestFixture]
public sealed class VerdictTests
{
    private const RecordSeverity Ok = RecordSeverity.Ok;
    private const RecordSeverity Info = RecordSeverity.Info;
    private const RecordSeverity Attention = RecordSeverity.Attention;
    private const RecordSeverity Unreadable = RecordSeverity.Unreadable;

    [TestCase(0, AtrReportVerdict.Clean)]
    [TestCase(4, AtrReportVerdict.Attention)]
    [TestCase(5, AtrReportVerdict.Unreadable)]
    [TestCase(2, AtrReportVerdict.UsageError)]
    [TestCase(1, AtrReportVerdict.Failed)]
    [TestCase(3, AtrReportVerdict.Failed)]
    [TestCase(255, AtrReportVerdict.Failed)]
    public void TheExitStatusStatesTheVerdict(int exitCode, AtrReportVerdict expected)
    {
        Assert.That(Verdicts.FromExit(exitCode), Is.EqualTo(expected));
    }

    [TestCase(0, AtrReportVerdict.Clean)]
    [TestCase(4, AtrReportVerdict.Attention)]
    [TestCase(5, AtrReportVerdict.Unreadable)]
    public void AStreamWithoutRowsKeepsTheExitVerdictWithZeroCounts(int exitCode, AtrReportVerdict expected)
    {
        var outcome = Verdicts.ForRecords(exitCode, []);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome.Verdict, Is.EqualTo(expected));
            Assert.That(outcome.SnapshotErrorCode, Is.Null);
            Assert.That(outcome.Counts, Is.Not.Null);
            Assert.That(outcome.Counts!.Ok + outcome.Counts.Info + outcome.Counts.Attention + outcome.Counts.Unreadable,
                Is.Zero);
        }
    }

    [Test]
    public void ARowStreamWhoseFoldMatchesTheExitCountsEachSeverity()
    {
        var outcome = Verdicts.ForRecords(4, [Ok, Ok, Info, Attention]);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome.Verdict, Is.EqualTo(AtrReportVerdict.Attention));
            Assert.That((outcome.Counts!.Ok, outcome.Counts.Info, outcome.Counts.Attention, outcome.Counts.Unreadable),
                Is.EqualTo((2, 1, 1, 0)));
        }
    }

    [TestCase(0, new[] { Attention })]
    [TestCase(4, new[] { Unreadable })]
    [TestCase(4, new[] { Ok, Info })]
    [TestCase(5, new[] { Attention })]
    public void ARowStreamWhoseFoldDiffersFromTheExitIsMalformed(int exitCode, RecordSeverity[] severities)
    {
        var outcome = Verdicts.ForRecords(exitCode, severities);
        Assert.That((outcome.Verdict, outcome.SnapshotErrorCode, outcome.Counts),
            Is.EqualTo((AtrReportVerdict.Malformed, (AtrSnapshotErrorCode?)AtrSnapshotErrorCode.ExitFoldMismatch, (AtrRecordSeverityCounts?)null)));
    }

    [TestCase(1, AtrReportVerdict.Failed)]
    [TestCase(2, AtrReportVerdict.UsageError)]
    [TestCase(9, AtrReportVerdict.Failed)]
    public void AnExitThatIsNotAReadingHasNoCounts(int exitCode, AtrReportVerdict expected)
    {
        var outcome = Verdicts.ForRecords(exitCode, [Attention]);
        Assert.That((outcome.Verdict, outcome.Counts), Is.EqualTo((expected, (AtrRecordSeverityCounts?)null)));
    }

    [TestCase(0, AtrReportVerdict.Clean)]
    [TestCase(4, AtrReportVerdict.Attention)]
    [TestCase(5, AtrReportVerdict.Unreadable)]
    [TestCase(1, AtrReportVerdict.Failed)]
    public void ATextReportIsDecidedByItsExitAloneWithoutCounts(int exitCode, AtrReportVerdict expected)
    {
        var outcome = Verdicts.ForText(exitCode);
        Assert.That((outcome.Verdict, outcome.SnapshotErrorCode, outcome.Counts), Is.EqualTo((expected, (AtrSnapshotErrorCode?)null, (AtrRecordSeverityCounts?)null)));
    }
}
