using System.Text;
using System.Text.Json;
using DagNodes.ATR.Contracts.Records;

namespace DagNodes.ATR.Contracts.Tests;

/// <summary>Replays tests/vectors/vectors.json, the answers the reference decoder of ai-tools-records(5) gives. The
/// build copies the file beside the test assembly.</summary>
[TestFixture]
public sealed class RecordStreamTests
{
    private static readonly JsonElement Vectors = LoadVectors();

    private static IEnumerable<TestCaseData> Cases(string section) =>
        Vectors.GetProperty(section).EnumerateArray().Select((vector, index) =>
            new TestCaseData(vector).SetArgDisplayNames(vector.TryGetProperty("label", out var label)
                ? label.GetString()!
                : $"{section}[{index}] {vector.GetProperty("input").GetString()}"));

    private static IEnumerable<TestCaseData> FieldCases() => Cases("fields");

    private static IEnumerable<TestCaseData> ItemCases() => Cases("items");

    private static IEnumerable<TestCaseData> StreamCases() => Cases("streams");

    private static JsonElement LoadVectors()
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "vectors.json")));
        return document.RootElement.Clone();
    }

    [Test]
    public void TheVectorFileHoldsEveryKnownAnswerAndBothOutcomes()
    {
        var root = Vectors;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("provenance").GetProperty("atrCommit").GetString(), Has.Length.EqualTo(40));
            Assert.That(root.GetProperty("fields").GetArrayLength(), Is.GreaterThan(255));
            foreach (var section in new[] { "fields", "items", "streams" })
            {
                var outputs = root.GetProperty(section).EnumerateArray()
                    .Select(v => v.GetProperty(section == "fields" ? "output" : section == "items" ? "components" : "rows"))
                    .ToList();
                Assert.That(outputs, Has.Some.Matches<JsonElement>(o => o.ValueKind == JsonValueKind.Null), section);
                Assert.That(outputs, Has.Some.Matches<JsonElement>(o => o.ValueKind != JsonValueKind.Null), section);
            }
        }
    }

    /// <summary>An input with two faults is refused for the same one, whichever of them comes first: a reader logs the
    /// reason, so it does not depend on how the decoder walks the input.</summary>
    [TestCase("\\q\n", TestName = "{m}(a field too few and an unknown escape)")]
    [TestCase("\\q\t\t\t\t\t\t\t\t\t\t\t\n", TestName = "{m}(a field too many and an unknown escape)")]
    public void ARowOfAnotherLengthIsRefusedForItsLength(string row) =>
        Assert.That(() => RecordStream.Read(Encoding.ASCII.GetBytes(string.Join('\t', RecordStream.CanonicalColumns) + "\n" + row)),
            Throws.TypeOf<FormatException>().With.Message.EqualTo("field count differs from the header"));

    [TestCase("\t\\q")]
    [TestCase("\\q\t")]
    public void AnItemWithAnEmptyComponentAndAnUnknownEscapeIsRefusedForTheEscape(string item) =>
        Assert.That(() => RecordStream.SplitItem(Encoding.ASCII.GetBytes(item)),
            Throws.TypeOf<FormatException>().With.Message.EqualTo("unknown escape"));

    [TestCase("\\q\u0001")]
    [TestCase("\u0001\\q")]
    [TestCase("\u0001\\")]
    [TestCase("\\x1\u0001")]
    public void AFieldWithARawByteAndABadEscapeIsRefusedForTheByte(string field) =>
        Assert.That(() => RecordStream.DecodeField(Encoding.ASCII.GetBytes(field)),
            Throws.TypeOf<FormatException>().With.Message.EqualTo("raw byte outside 0x20-0x7e"));

    [TestCaseSource(nameof(FieldCases))]
    public void DecodeFieldAgreesWithThePageDecoder(JsonElement vector)
    {
        var input = Convert.FromHexString(vector.GetProperty("input").GetString()!);
        var expected = vector.GetProperty("output");
        if (expected.ValueKind == JsonValueKind.Null)
        {
            Assert.Throws<FormatException>(() => RecordStream.DecodeField(input));
        }
        else
        {
            Assert.That(Convert.ToHexStringLower(RecordStream.DecodeField(input)), Is.EqualTo(expected.GetString()));
        }
    }

    [TestCaseSource(nameof(ItemCases))]
    public void DecodeItemAgreesWithThePageDecoder(JsonElement vector)
    {
        var input = Convert.FromHexString(vector.GetProperty("input").GetString()!);
        var expected = vector.GetProperty("components");
        if (expected.ValueKind == JsonValueKind.Null)
        {
            Assert.Throws<FormatException>(() => RecordStream.DecodeItem(input));
        }
        else
        {
            Assert.That(RecordStream.DecodeItem(input).Select(Convert.ToHexStringLower),
                Is.EqualTo(expected.EnumerateArray().Select(c => c.GetString())));
        }
    }

    [TestCaseSource(nameof(StreamCases))]
    public void ReadAgreesWithThePageDecoder(JsonElement vector)
    {
        var input = Convert.FromHexString(vector.GetProperty("input").GetString()!);
        var expected = vector.GetProperty("rows");
        if (expected.ValueKind == JsonValueKind.Null)
        {
            Assert.Throws<FormatException>(() => RecordStream.Read(input));
            return;
        }

        var rows = RecordStream.Read(input);
        var expectedRows = expected.EnumerateArray()
            .Select(row => row.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()))
            .ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(rows.Select(row => row.ToDictionary(p => p.Key, p => Convert.ToHexStringLower(p.Value))),
                Is.EqualTo(expectedRows));
            Assert.That(RecordExit.Fold(rows.Select(row => RecordSeverities.FromField(row["severity"]))),
                Is.EqualTo(vector.GetProperty("exit").GetInt32()), "the fold of the rows' severities");
        }
    }
}
