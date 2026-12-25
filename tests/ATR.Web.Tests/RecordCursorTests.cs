using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using ATR.Web.Platform.Paging;
using ATR.Web.ServiceInterface.Records;
using ATR.Web.ServiceModel.Types;

namespace ATR.Web.Tests;

[TestFixture]
public sealed class RecordCursorTests
{
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

    private static readonly RecordCursor Cursor = new("layout", "20261105T120000Z", 50, AtrRecordSeverity.Attention);

    private static string Sign(string json)
    {
        var payload = Encoding.UTF8.GetBytes(json);
        return Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(HMACSHA256.HashData(Key, payload));
    }

    /// <summary>What <paramref name="text"/> reads as, or null where it is refused, which hands out no cursor.</summary>
    private static RecordCursor? Decode(RecordCursorCodec recordCursorCodec, string? text)
    {
        var isRead = recordCursorCodec.TryDecode(text!, out var value);
        Assert.That(value is not null, Is.EqualTo(isRead), "a refused text hands out no cursor");
        return value;
    }

    [Test]
    public void ACursorRoundTripsUnderTheKeyThatSignedIt()
    {
        var codec = new RecordCursorCodec();
        var text = codec.Encode(Cursor);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Decode(codec, text), Is.EqualTo(Cursor));
            Assert.That(Decode(codec, codec.Encode(Cursor with { Severity = null })), Is.EqualTo(Cursor with { Severity = null }));
            Assert.That(text, Has.Length.LessThanOrEqualTo(CursorCodec.MaxLength));
            Assert.That(text, Does.Match("^[A-Za-z0-9_-]+\\.[A-Za-z0-9_-]+$"), "URL-safe without escaping");
        }
    }

    [Test]
    public void TheCursorIsTheSignedJsonOfItsFiveMembersInOrder()
    {
        var codec = new RecordCursorCodec(new CursorCodec(Key));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(codec.Encode(Cursor), Is.EqualTo(
                Sign("{\"v\":1,\"r\":\"layout\",\"s\":\"20261105T120000Z\",\"p\":50,\"f\":\"Attention\"}")));
            Assert.That(codec.Encode(Cursor with { Severity = null }), Is.EqualTo(
                Sign("{\"v\":1,\"r\":\"layout\",\"s\":\"20261105T120000Z\",\"p\":50}")), "no filter, no member");
        }
    }

    [Test]
    public void TheLargestCursorOfAReportIsOneTheCodecIssues()
    {
        var codec = new RecordCursorCodec();
        using (Assert.EnterMultipleScope())
        {
            foreach (var report in ReportNames.All)
            {
                var largest = new RecordCursor(report.Name, "20261105T120000Z", int.MaxValue, AtrRecordSeverity.Unreadable);
                Assert.That(Decode(codec, codec.Encode(largest)), Is.EqualTo(largest), report.Name);
            }
        }
    }

    [Test]
    public void ACursorFromAnotherProcessIsRejected() =>
        Assert.That(Decode(new RecordCursorCodec(), new RecordCursorCodec().Encode(Cursor)), Is.Null);

    [Test]
    public void AChangedPayloadOrSignatureByteIsRejected()
    {
        var codec = new RecordCursorCodec(new CursorCodec(Key));
        var text = codec.Encode(Cursor);
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        string Flip(int index) => text[..index] + (text[index] == 'A' ? 'B' : 'A') + text[(index + 1)..];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Decode(codec, text), Is.EqualTo(Cursor), "control: the unchanged cursor decodes");
            Assert.That(Decode(codec, Flip(2)), Is.Null, "payload byte");
            Assert.That(Decode(codec, Flip(dot + 2)), Is.Null, "signature byte");
        }
    }

    [TestCase("")]
    [TestCase(".")]
    [TestCase("abc")]
    [TestCase("abc.")]
    [TestCase(".abc")]
    [TestCase("a+b.c/d")]
    [TestCase("abc=.def")]
    public void AStringOutsideTheFormIsRejected(string text) => Assert.That(Decode(new RecordCursorCodec(new CursorCodec(Key)), text), Is.Null);

    [Test]
    public void AnOversizedCursorIsRejectedBeforeDecoding()
    {
        var codec = new RecordCursorCodec(new CursorCodec(Key));
        var padded = Sign("{\"v\":1,\"r\":\"layout\",\"s\":\"20261105T120000Z\",\"p\":0" + new string(' ', 200) + "}");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(padded, Has.Length.GreaterThan(CursorCodec.MaxLength));
            Assert.That(Decode(codec, padded), Is.Null);
        }
    }

    [TestCase("{\"v\":1,\"r\":\"layout\",\"s\":\"20261105T120000Z\",\"p\":0}", true)]
    [TestCase("{\"v\":2,\"r\":\"layout\",\"s\":\"20261105T120000Z\",\"p\":0}", false)]
    [TestCase("{\"v\":1,\"r\":\"Layout\",\"s\":\"20261105T120000Z\",\"p\":0}", false)]
    [TestCase("{\"v\":1,\"r\":\"layout\",\"s\":\"../20261105T120000Z\",\"p\":0}", false)]
    [TestCase("{\"v\":1,\"r\":\"layout\",\"s\":\"20261105T120000Z\",\"p\":-1}", false)]
    [TestCase("{\"v\":1,\"r\":\"layout\",\"s\":\"20261105T120000Z\",\"p\":\"5\"}", false)]
    [TestCase("{\"v\":1,\"r\":\"layout\",\"s\":\"20261105T120000Z\",\"p\":0,\"f\":\"Attention\"}", true)]
    [TestCase("{\"v\":1,\"r\":\"layout\",\"s\":\"20261105T120000Z\",\"p\":0,\"f\":\"advisory\"}", false)]
    [TestCase("{\"v\":1,\"r\":\"layout\",\"s\":\"20261105T120000Z\",\"p\":0,\"x\":1}", false)]
    [TestCase("{\"v\":1,\"s\":\"20261105T120000Z\",\"p\":0}", false)]
    [TestCase("[1]", false)]
    [TestCase("not json", false)]
    public void ASignedPayloadIsCheckedFieldByField(string json, bool accepted) =>
        Assert.That(Decode(new RecordCursorCodec(new CursorCodec(Key)), Sign(json)) is not null, Is.EqualTo(accepted));
}
