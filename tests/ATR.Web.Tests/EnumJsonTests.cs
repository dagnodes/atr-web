using System.Text.Json;
using ATR.Web.ServiceModel.Types;

namespace ATR.Web.Tests;

/// <summary>The enums of the reports' model as the application's JSON options write and read them: each member is
/// written as its name, and a number is neither written nor read. None of them has
/// a member at zero, so the options refuse zero in every position a value can stand in; this is the second check
/// behind the model's setters (<c>ContractTests.ScalarAssessmentsRefuseZeroAtAssignment</c>), and the one a list
/// or an optional value has.</summary>
[TestFixture]
[Category("Contract")]
public sealed class EnumJsonTests
{
    private static readonly Type[] Enums = [
        typeof(AtrRecordSeverity), typeof(AtrReportKind), typeof(AtrReportVerdict), typeof(AtrSnapshotErrorCode),
    ];

    private JsonSerializerOptions _options = null!;

    /// <summary>An enum in each position, without the model's setters, so the serializer is what refuses.</summary>
    private sealed class Shapes
    {
        public AtrReportVerdict Direct { get; set; } = AtrReportVerdict.Clean;

        public AtrReportVerdict? Optional { get; set; }

        public List<AtrReportVerdict> Items { get; set; } = [];

        public List<AtrReportVerdict?> OptionalItems { get; set; } = [];
    }

    [OneTimeSetUp]
    public async Task ReadOptionsAsync() => _options = await TestHost.SerializerOptionsAsync().ConfigureAwait(false);

    [Test]
    public void TheTokensAreTheseAndNoOther()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Tokens(typeof(AtrRecordSeverity)), Is.EqualTo(new[] { "Ok", "Info", "Attention", "Unreadable" }));
            Assert.That(Tokens(typeof(AtrReportKind)), Is.EqualTo(new[] { "Records", "Text" }));
            Assert.That(Tokens(typeof(AtrReportVerdict)), Is.EqualTo(new[]
            {
                "Clean", "Attention", "Unreadable", "UsageError", "Failed", "NotCollected", "Malformed",
            }));
            Assert.That(Tokens(typeof(AtrSnapshotErrorCode)), Is.EqualTo(new[]
            {
                "StreamMalformed", "StreamTooLarge", "ExitFoldMismatch", "MetaMissing", "ExitUnreadable", "TimedOut",
            }));
        }

        string?[] Tokens(Type type) => [.. Enum.GetValues(type).Cast<object>()
            .Select(member => JsonSerializer.Deserialize<string>(JsonSerializer.Serialize(member, type, _options)))];
    }

    [TestCaseSource(nameof(Enums))]
    public void EveryMemberIsWrittenAsItsNameAndReadBack(Type type)
    {
        using (Assert.EnterMultipleScope())
        {
            foreach (var member in Enum.GetValues(type))
            {
                var json = JsonSerializer.Serialize(member, type, _options);
                Assert.That(json, Is.EqualTo($"\"{member}\""));
                Assert.That(JsonSerializer.Deserialize(json, type, _options), Is.EqualTo(member));
            }
        }
    }

    [TestCaseSource(nameof(Enums))]
    public void AValueThatIsNoMemberIsNotWritten(Type type)
    {
        using (Assert.EnterMultipleScope())
        {
            foreach (var number in new[] { 0, -1, Enum.GetNames(type).Length + 1, 99 })
            {
                Assert.That(() => JsonSerializer.Serialize(Enum.ToObject(type, number), type, _options),
                    Throws.TypeOf<JsonException>(), $"({type.Name}){number}");
            }
        }
    }

    [TestCaseSource(nameof(Enums))]
    public void ANumberAndATokenOutsideTheSetAreNotRead(Type type)
    {
        using (Assert.EnterMultipleScope())
        {
            foreach (var json in new[] { "0", "1", "\"0\"", "\"1\"", "\"unspecified\"", "\"\"", "null", "[\"Ok\"]" })
            {
                Assert.That(() => JsonSerializer.Deserialize(json, type, _options), Throws.TypeOf<JsonException>(),
                    $"{type.Name} from {json}");
            }
        }
    }

    /// <summary>What the framework's converter reads beyond the tokens it writes: a name in another case, and names
    /// joined by a comma as the bitwise OR of their numbers, for an enum that is no set of flags too. No request of
    /// the service reads an enum from JSON (the <c>severity</c> parameter is compared with the names one by one,
    /// <c>SeverityTokenTests</c>), so this is the reading of a client of the model; a request body that takes an
    /// enum needs a check of its own.</summary>
    [Test]
    public void TheConverterReadsAnotherCaseAndJoinedNames()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(JsonSerializer.Deserialize<AtrRecordSeverity>("\"OK\"", _options), Is.EqualTo(AtrRecordSeverity.Ok));
            Assert.That(JsonSerializer.Deserialize<AtrRecordSeverity>("\"Ok,Info\"", _options),
                Is.EqualTo(AtrRecordSeverity.Attention), "1 | 2");
            Assert.That(Enum.IsDefined(JsonSerializer.Deserialize<AtrReportKind>("\"Records,Text\"", _options)), Is.False);
            Assert.That(() => JsonSerializer.Deserialize<AtrReportSummary>(
                    """{"name":"layout","kind":"Records,Text","verdict":"Clean","stale":false}""", _options),
                Throws.TypeOf<ArgumentOutOfRangeException>(), "the model's setter refuses the combination");
        }
    }

    [Test]
    public void AZeroIsRefusedInEveryPositionAndNullIsAbsence()
    {
        const AtrReportVerdict zero = default;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(() => Write(new Shapes { Direct = zero }), Throws.TypeOf<JsonException>(), "a property");
            Assert.That(() => Write(new Shapes { Optional = zero }), Throws.TypeOf<JsonException>(), "a present optional");
            Assert.That(() => Write(new Shapes { Items = [AtrReportVerdict.Failed, zero] }), Throws.TypeOf<JsonException>(),
                "an element");
            Assert.That(() => Write(new Shapes { OptionalItems = [null, zero] }), Throws.TypeOf<JsonException>(),
                "an optional element");
            Assert.That(Write(new Shapes { Items = [AtrReportVerdict.Failed], OptionalItems = [null] }),
                Is.EqualTo("""{"direct":"Clean","items":["Failed"],"optionalItems":[null]}"""));
            Assert.That(JsonSerializer.Deserialize<Shapes>("""{"optional":null}""", _options)!.Optional, Is.Null);
            Assert.That(() => JsonSerializer.Deserialize<Shapes>("""{"optional":0}""", _options), Throws.TypeOf<JsonException>());
        }

        string Write(Shapes shapes) => JsonSerializer.Serialize(shapes, _options);
    }

    /// <summary>A model object cannot be read with a zero either: the member is required, and a number is refused
    /// by the converter before the setter sees it.</summary>
    [Test]
    public void ASummaryIsNotReadWithoutItsKindOrWithANumberForIt()
    {
        const string rest = "\"name\":\"layout\",\"verdict\":\"Clean\",\"stale\":false";
        using (Assert.EnterMultipleScope())
        {
            Assert.That(JsonSerializer.Deserialize<AtrReportSummary>($$"""{"kind":"Records",{{rest}}}""", _options)!.Kind,
                Is.EqualTo(AtrReportKind.Records));
            Assert.That(() => JsonSerializer.Deserialize<AtrReportSummary>($$"""{{{rest}}}""", _options),
                Throws.TypeOf<JsonException>(), "kind left out");
            Assert.That(() => JsonSerializer.Deserialize<AtrReportSummary>($$"""{"kind":0,{{rest}}}""", _options),
                Throws.TypeOf<JsonException>(), "kind as a number");
            Assert.That(() => JsonSerializer.Deserialize<AtrReportSummary>("""{"name":"layout","kind":"Records","verdict":"Clean"}""", _options),
                Throws.TypeOf<JsonException>(), "stale left out");
        }
    }
}
