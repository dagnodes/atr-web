using ATR.WebUI.ServiceInterface.Records;
using ATR.WebUI.ServiceModel.Types;

namespace ATR.WebUI.Tests;

[TestFixture]
public sealed class VerdictTests
{
    private const Severity Ok = Severity.Ok;
    private const Severity Info = Severity.Info;
    private const Severity Attention = Severity.Attention;
    private const Severity Unreadable = Severity.Unreadable;

    [TestCase(0, Verdict.Clean)]
    [TestCase(4, Verdict.Attention)]
    [TestCase(5, Verdict.Unreadable)]
    [TestCase(2, Verdict.Usage)]
    [TestCase(1, Verdict.Failed)]
    [TestCase(3, Verdict.Failed)]
    [TestCase(255, Verdict.Failed)]
    public void TheExitStatusStatesTheVerdict(int exitCode, Verdict expected)
    {
        Assert.That(Verdicts.FromExit(exitCode), Is.EqualTo(expected));
    }

    [TestCase(new Severity[0], 0)]
    [TestCase(new[] { Ok, Info }, 0)]
    [TestCase(new[] { Ok, Attention, Info }, 4)]
    [TestCase(new[] { Attention, Unreadable, Attention }, 5)]
    public void TheFoldIsThePageFold(Severity[] severities, int expected)
    {
        Assert.That(Verdicts.Fold(severities), Is.EqualTo(expected));
    }

    [TestCase(0, Verdict.Clean)]
    [TestCase(4, Verdict.Attention)]
    [TestCase(5, Verdict.Unreadable)]
    public void AStreamWithoutRowsKeepsTheExitVerdictWithZeroCounts(int exitCode, Verdict expected)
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
            Assert.That(outcome.Verdict, Is.EqualTo(Verdict.Attention));
            Assert.That((outcome.Counts!.Ok, outcome.Counts.Info, outcome.Counts.Attention, outcome.Counts.Unreadable),
                Is.EqualTo((2, 1, 1, 0)));
        }
    }

    [TestCase(0, new[] { Attention })]
    [TestCase(4, new[] { Unreadable })]
    [TestCase(4, new[] { Ok, Info })]
    [TestCase(5, new[] { Attention })]
    public void ARowStreamWhoseFoldDiffersFromTheExitIsMalformed(int exitCode, Severity[] severities)
    {
        var outcome = Verdicts.ForRecords(exitCode, severities);
        Assert.That((outcome.Verdict, outcome.ErrorCode, outcome.Counts),
            Is.EqualTo((Verdict.Malformed, ReportErrorCodes.ExitFoldMismatch, (SeverityCounts?)null)));
    }

    [TestCase(1, Verdict.Failed)]
    [TestCase(2, Verdict.Usage)]
    [TestCase(9, Verdict.Failed)]
    public void AnExitThatIsNotAReadingHasNoCounts(int exitCode, Verdict expected)
    {
        var outcome = Verdicts.ForRecords(exitCode, [Attention]);
        Assert.That((outcome.Verdict, outcome.Counts), Is.EqualTo((expected, (SeverityCounts?)null)));
    }

    [TestCase(0, Verdict.Clean)]
    [TestCase(4, Verdict.Attention)]
    [TestCase(5, Verdict.Unreadable)]
    [TestCase(1, Verdict.Failed)]
    public void ATextReportIsDecidedByItsExitAloneWithoutCounts(int exitCode, Verdict expected)
    {
        var outcome = Verdicts.ForText(exitCode);
        Assert.That((outcome.Verdict, outcome.ErrorCode, outcome.Counts), Is.EqualTo((expected, (string?)null, (SeverityCounts?)null)));
    }
}
