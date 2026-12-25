using System.Reflection;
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
            Assert.That((RecordSeverities.TryParse(field, out var severity), severity), Is.EqualTo((true, expected)));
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
            Assert.That((RecordSeverities.TryParse(field, out var severity), severity), Is.EqualTo((false, default(RecordSeverity))));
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
    [TestCase(new[] { (RecordSeverity)0 })]
    [TestCase(new[] { Ok, (RecordSeverity)0 })]
    [TestCase(new[] { Unreadable, (RecordSeverity)99 })]
    public void TheFoldRefusesAValueThatIsNoSeverity(RecordSeverity[] severities)
    {
        // A value the enum does not define is a caller's defect, not a token of a stream: FromField gives none.
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordExit.Fold(severities));
    }

    /// <summary>The public numbers: a consumer that lists the members sees the severities the fold accepts, and a value
    /// nobody assigned is none of them, so it does not fold as a clean row.</summary>
    [Test]
    public void ZeroIsNoSeverity()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Enum.IsDefined(default(RecordSeverity)), Is.False);
            Assert.That(Enum.GetValues<RecordSeverity>().Select(severity => (severity.ToString(), (int)severity)),
                Is.EqualTo(new[] { ("Ok", 1), ("Info", 2), ("Attention", 3), ("Unreadable", 4) }));
            // After the status is already 5, so the refusal does not depend on what the fold has seen.
            Assert.Throws<ArgumentOutOfRangeException>(() => RecordExit.Fold([Unreadable, default]));
            Assert.That(RecordSeverities.TryParse("0"u8, out _), Is.False);
        }
    }

    /// <summary>No enum of the library names its zero, by an alias either: a member at zero would be what an
    /// unassigned value reads as. A zero that is a value of its set is added here by type and member.</summary>
    [Test]
    public void NoEnumOfTheLibraryHasAMemberAtZero()
    {
        var enums = typeof(RecordSeverity).Assembly.GetExportedTypes().Where(type => type.IsEnum).ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(enums, Does.Contain(typeof(RecordSeverity)));
            foreach (var type in enums)
            {
                var zero = Activator.CreateInstance(type);
                var names = type.GetFields(BindingFlags.Public | BindingFlags.Static)
                    .Where(field => Equals(field.GetValue(null), zero)).Select(field => field.Name);
                Assert.That(names, Is.Empty, $"{type.Name} names its zero");
            }
        }
    }
}
