using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using ATR.Web.Platform.Paging;
using ATR.Web.ServiceInterface.Endpoints;
using ATR.Web.ServiceInterface.Records;
using ATR.Web.ServiceModel.Types;
using DagNodes.ATR.Contracts.Records;

namespace ATR.Web.Tests;

/// <summary>One severity has one token wherever the API spells it: in the JSON of a response, in the cursor and in
/// the <c>severity</c> parameter. The token is the member's name, and <see cref="AtrRecordSeverities"/> holds it; the
/// record stream the library decodes has the same names in lower case. Each of these readers is walked with every
/// severity.</summary>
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
    public void ASeverityHasOneTokenInTheResponseTheCursorAndTheParameter(AtrRecordSeverity severity)
    {
        var token = AtrRecordSeverities.Token(severity);
        var codec = new RecordCursorCodec(new CursorCodec(new byte[32]));
        var cursor = codec.Encode(new RecordCursor("layout", SnapshotId, 50, severity));
        var payload = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(cursor.AsSpan(0, cursor.IndexOf('.', StringComparison.Ordinal))));
        var (query, errors) = QueryValidation.Validate("layout", null, token, null, null, codec);
        var (resumed, _) = QueryValidation.Validate("layout", null, null, cursor, null, codec);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(RecordSeverities.TryParse(Encoding.ASCII.GetBytes(StreamToken(severity)), out var decoded)
                ? AtrRecordSeverities.From(decoded)
                : (AtrRecordSeverity?)null, Is.EqualTo(severity), "the stream's decoder");
            Assert.That(JsonSerializer.Serialize(severity, _options), Is.EqualTo($"\"{token}\""), "the response");
            Assert.That(JsonSerializer.Deserialize<AtrRecordSeverity>($"\"{token}\"", _options), Is.EqualTo(severity));
            Assert.That((AtrRecordSeverities.TryParse(token, out var named), named), Is.EqualTo((true, severity)));
            Assert.That(payload, Does.EndWith($",\"f\":\"{token}\"}}"), "the cursor's payload");
            Assert.That((codec.TryDecode(cursor, out var read), read?.Severity), Is.EqualTo((true, (AtrRecordSeverity?)severity)), "the cursor");
            Assert.That(errors, Is.Empty);
            Assert.That(query?.Severity, Is.EqualTo(severity), "the parameter");
            Assert.That(resumed?.Severity, Is.EqualTo(severity), "a page read with the cursor alone");
        }
    }

    /// <summary>The parameter is written by a person too, who may copy the token of the command's own output.</summary>
    [TestCaseSource(nameof(Severities))]
    public void TheParameterReadsATokenInAnyCase(AtrRecordSeverity severity)
    {
        using (Assert.EnterMultipleScope())
        {
            foreach (var token in new[] { StreamToken(severity), severity.ToString().ToUpperInvariant() })
            {
                var (query, errors) = QueryValidation.Validate("layout", null, token, null, null, new RecordCursorCodec());
                Assert.That(errors, Is.Empty, token);
                Assert.That(query?.Severity, Is.EqualTo(severity), token);
            }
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

    [TestCase("0")]
    [TestCase("1")]
    [TestCase("")]
    [TestCase("advisory")]
    [TestCase("Ok,Info")]
    [TestCase(" Ok")]
    public void ATokenOutsideTheFourNamesNoSeverityOfTheParameter(string token)
    {
        var (query, errors) = QueryValidation.Validate("layout", null, token, null, null, new RecordCursorCodec());
        using (Assert.EnterMultipleScope())
        {
            Assert.That((AtrRecordSeverities.TryParse(token, out var named), named), Is.EqualTo((false, default(AtrRecordSeverity))));
            Assert.That(query, Is.Null);
            Assert.That(errors.Select(error => (error.ErrorCode, error.FieldName, error.Message)), Is.EqualTo(new[]
            {
                ("Enum", "Severity", "severity is one of Ok, Info, Attention, Unreadable."),
            }));
        }
    }

    /// <summary>The token of <c>ai-tools-records(5)</c>, which spells a severity in lower case.</summary>
    [SuppressMessage("Globalization", "CA1308", Justification = "The stream's tokens are lower-case.")]
    private static string StreamToken(AtrRecordSeverity severity) => severity.ToString().ToLowerInvariant();
}
