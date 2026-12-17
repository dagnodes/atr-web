using System.Text;
using DagNodes.ATR.Contracts.Records;

namespace DagNodes.ATR.Contracts.Tests;

/// <summary>The severity tokens and the exit fold of ai-tools-records(5), SEVERITY AND EXIT STATUS.</summary>
[TestFixture]
public sealed class RecordSeverityTests
{
    private const RecordSeverity Ok = RecordSeverity.Ok;
    private const RecordSeverity Info = RecordSeverity.Info;
    private const RecordSeverity Attention = RecordSeverity.Attention;
    private const RecordSeverity Unreadable = RecordSeverity.Unreadable;

    [TestCase("ok", Ok)]
    [TestCase("info", Info)]
    [TestCase("attention", Attention)]
    [TestCase("unreadable", Unreadable)]
    public void ATokenOfTheFourNamesItsSeverity(string token, RecordSeverity expected)
    {
        var field = Encoding.ASCII.GetBytes(token);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(RecordSeverities.TryParse(field), Is.EqualTo(expected));
            Assert.That(RecordSeverities.FromField(field), Is.EqualTo(expected));
        }
    }

    [TestCase("")]
    [TestCase("OK")]
    [TestCase("Info")]
    [TestCase("ok ")]
    [TestCase(" ok")]
    [TestCase("okay")]
    [TestCase("unreadabl")]
    [TestCase("advisory")]
    [TestCase("ok\n")]
    [TestCase("ÿ")]
    public void ATokenOutsideTheFourNamesNoSeverityAndReadsAsAttention(string token)
    {
        // Latin-1 gives the last case the single byte 0xff, which is not UTF-8.
        var field = Encoding.Latin1.GetBytes(token);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(RecordSeverities.TryParse(field), Is.Null);
            Assert.That(RecordSeverities.FromField(field), Is.EqualTo(Attention));
        }
    }

    [TestCase(new RecordSeverity[0], 0)]
    [TestCase(new[] { Ok, Info }, 0)]
    [TestCase(new[] { Ok, Attention, Info }, 4)]
    [TestCase(new[] { Attention, Unreadable, Attention }, 5)]
    public void TheFoldIsThePageFold(RecordSeverity[] severities, int expected)
    {
        Assert.That(RecordExit.Fold(severities), Is.EqualTo(expected));
    }

    [TestCase(new[] { (RecordSeverity)99 })]
    [TestCase(new[] { (RecordSeverity)(-1) })]
    [TestCase(new[] { Ok, (RecordSeverity)4 })]
    [TestCase(new[] { Unreadable, (RecordSeverity)99 })]
    public void TheFoldRefusesAValueThatIsNoSeverity(RecordSeverity[] severities)
    {
        // A value the enum does not define is a caller's defect, not a token of a stream: FromField gives none.
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordExit.Fold(severities));
    }
}
