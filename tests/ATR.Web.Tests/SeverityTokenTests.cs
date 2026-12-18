using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using ATR.Web.Platform.Paging;
using ATR.Web.ServiceInterface.Endpoints;
using ATR.Web.ServiceInterface.Records;
using ATR.Web.ServiceModel.Types;
using DagNodes.ATR.Contracts.Records;

namespace ATR.Web.Tests;

/// <summary>One severity has one token wherever it is spelled: in the record stream the library decodes, in the JSON
/// of a response, in the cursor and in the <c>severity</c> parameter. <see cref="AtrRecordSeverities"/> holds the
/// token; each of the four readers is walked with every severity.</summary>
[TestFixture]
[Category("Contract")]
public sealed class SeverityTokenTests
{
    private const string SnapshotId = "20261105T120000Z";

    private static readonly AtrRecordSeverity[] Severities = Enum.GetValues<AtrRecordSeverity>();

    private JsonSerializerOptions _options = null!;

    [OneTimeSetUp]
    public async Task ReadOptionsAsync() => _options = await TestHost.SerializerOptionsAsync().ConfigureAwait(false);

    [TestCaseSource(nameof(Severities))]
    public void ASeverityHasOneTokenInTheStreamTheResponseTheCursorAndTheParameter(AtrRecordSeverity severity)
    {
        var token = AtrRecordSeverities.Token(severity);
        var codec = new RecordCursorCodec(new CursorCodec(new byte[32]));
        var cursor = codec.Encode(new RecordCursor("layout", SnapshotId, 50, severity));
        var payload = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(cursor.AsSpan(0, cursor.IndexOf('.', StringComparison.Ordinal))));
        var (query, errors) = QueryValidation.Validate("layout", null, token, null, null, codec);
        var (resumed, _) = QueryValidation.Validate("layout", null, null, cursor, null, codec);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(RecordSeverities.TryParse(Encoding.ASCII.GetBytes(token)) is { } decoded
                ? AtrRecordSeverities.From(decoded)
                : (AtrRecordSeverity?)null, Is.EqualTo(severity), "the stream's decoder");
            Assert.That(JsonSerializer.Serialize(severity, _options), Is.EqualTo($"\"{token}\""), "the response");
            Assert.That(JsonSerializer.Deserialize<AtrRecordSeverity>($"\"{token}\"", _options), Is.EqualTo(severity));
            Assert.That(AtrRecordSeverities.TryParse(token), Is.EqualTo(severity));
            Assert.That(payload, Does.EndWith($",\"f\":\"{token}\"}}"), "the cursor's payload");
            Assert.That(codec.TryDecode(cursor)?.Severity, Is.EqualTo(severity), "the cursor");
            Assert.That(errors, Is.Empty);
            Assert.That(query?.Severity, Is.EqualTo(severity), "the parameter");
            Assert.That(resumed?.Severity, Is.EqualTo(severity), "a page read with the cursor alone");
        }
    }

    [Test]
    public void TheStreamAndTheApiHoldTheSameSeveritiesAndTheMessageListsTheirTokens()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Enum.GetValues<RecordSeverity>().Select(AtrRecordSeverities.From), Is.EqualTo(Severities));
            Assert.That(Enum.GetNames<RecordSeverity>(), Is.EqualTo(Enum.GetNames<AtrRecordSeverity>()));
            Assert.That(string.Join(", ", Severities.Select(AtrRecordSeverities.Token)), Is.EqualTo(AtrRecordSeverities.TokenList));
        }
    }

    [Test]
    public void AValueThatIsNoSeverityHasNoTokenAndNoApiSeverity()
    {
        using (Assert.EnterMultipleScope())
        {
            foreach (var number in new[] { 0, 5, -1 })
            {
                Assert.That(() => AtrRecordSeverities.Token((AtrRecordSeverity)number),
                    Throws.TypeOf<ArgumentOutOfRangeException>(), $"token of {number}");
                Assert.That(() => AtrRecordSeverities.From((RecordSeverity)number),
                    Throws.TypeOf<ArgumentOutOfRangeException>(), $"from {number}");
                Assert.That(() => new RecordCursorCodec().Encode(new RecordCursor("layout", SnapshotId, 0, (AtrRecordSeverity)number)),
                    Throws.TypeOf<ArgumentOutOfRangeException>(), $"cursor of {number}");
            }
        }
    }

    [TestCase("OK")]
    [TestCase("Attention")]
    [TestCase("0")]
    [TestCase("1")]
    [TestCase("")]
    [TestCase("advisory")]
    [TestCase("ok,info")]
    public void ATokenOutsideTheFourNamesNoSeverityOfTheParameter(string token)
    {
        var (query, errors) = QueryValidation.Validate("layout", null, token, null, null, new RecordCursorCodec());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(AtrRecordSeverities.TryParse(token), Is.Null);
            Assert.That(query, Is.Null);
            Assert.That(errors.Select(error => (error.ErrorCode, error.FieldName, error.Message)), Is.EqualTo(new[]
            {
                ("UnknownValue", "severity", "severity is one of ok, info, attention, unreadable."),
            }));
        }
    }
}
