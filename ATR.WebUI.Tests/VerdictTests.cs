using ATR.WebUI.ServiceInterface.Records;
using ATR.WebUI.ServiceModel.Types;

namespace ATR.WebUI.Tests;

[TestFixture]
public sealed class VerdictTests
{
    private const AtrSeverity Ok = AtrSeverity.Ok;
    private const AtrSeverity Info = AtrSeverity.Info;
    private const AtrSeverity Attention = AtrSeverity.Attention;
    private const AtrSeverity Unreadable = AtrSeverity.Unreadable;

    [TestCase(0, AtrVerdict.Clean)]
    [TestCase(4, AtrVerdict.Attention)]
    [TestCase(5, AtrVerdict.Unreadable)]
    [TestCase(2, AtrVerdict.Usage)]
    [TestCase(1, AtrVerdict.Failed)]
    [TestCase(3, AtrVerdict.Failed)]
    [TestCase(255, AtrVerdict.Failed)]
    public void TheExitStatusStatesTheVerdict(int exitCode, AtrVerdict expected)
    {
        Assert.That(Verdicts.FromExit(exitCode), Is.EqualTo(expected));
    }

    [TestCase(new AtrSeverity[0], 0)]
    [TestCase(new[] { Ok, Info }, 0)]
    [TestCase(new[] { Ok, Attention, Info }, 4)]
    [TestCase(new[] { Attention, Unreadable, Attention }, 5)]
    public void TheFoldIsThePageFold(AtrSeverity[] severities, int expected)
    {
        Assert.That(Verdicts.Fold(severities), Is.EqualTo(expected));
    }

    [TestCase(0, AtrVerdict.Clean)]
    [TestCase(4, AtrVerdict.Attention)]
    [TestCase(5, AtrVerdict.Unreadable)]
    public void AStreamWithoutRowsKeepsTheExitVerdictWithZeroCounts(int exitCode, AtrVerdict expected)
    {
        var outcome = Verdicts.ForRecords(exitCode, []);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome.Verdict, Is.EqualTo(expected));
            Assert.That(outcome.ErrorCode, Is.Null);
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
            Assert.That(outcome.Verdict, Is.EqualTo(AtrVerdict.Attention));
            Assert.That((outcome.Counts!.Ok, outcome.Counts.Info, outcome.Counts.Attention, outcome.Counts.Unreadable),
                Is.EqualTo((2, 1, 1, 0)));
        }
    }

    [TestCase(0, new[] { Attention })]
    [TestCase(4, new[] { Unreadable })]
    [TestCase(4, new[] { Ok, Info })]
    [TestCase(5, new[] { Attention })]
    public void ARowStreamWhoseFoldDiffersFromTheExitIsMalformed(int exitCode, AtrSeverity[] severities)
    {
        var outcome = Verdicts.ForRecords(exitCode, severities);
        Assert.That((outcome.Verdict, outcome.ErrorCode, outcome.Counts),
            Is.EqualTo((AtrVerdict.Malformed, ReportErrorCodes.ExitFoldMismatch, (AtrSeverityCounts?)null)));
    }

    [TestCase(1, AtrVerdict.Failed)]
    [TestCase(2, AtrVerdict.Usage)]
    [TestCase(9, AtrVerdict.Failed)]
    public void AnExitThatIsNotAReadingHasNoCounts(int exitCode, AtrVerdict expected)
    {
        var outcome = Verdicts.ForRecords(exitCode, [Attention]);
        Assert.That((outcome.Verdict, outcome.Counts), Is.EqualTo((expected, (AtrSeverityCounts?)null)));
    }

    [TestCase(0, AtrVerdict.Clean)]
    [TestCase(4, AtrVerdict.Attention)]
    [TestCase(5, AtrVerdict.Unreadable)]
    [TestCase(1, AtrVerdict.Failed)]
    public void ATextReportIsDecidedByItsExitAloneWithoutCounts(int exitCode, AtrVerdict expected)
    {
        var outcome = Verdicts.ForText(exitCode);
        Assert.That((outcome.Verdict, outcome.ErrorCode, outcome.Counts), Is.EqualTo((expected, (string?)null, (AtrSeverityCounts?)null)));
    }
}
