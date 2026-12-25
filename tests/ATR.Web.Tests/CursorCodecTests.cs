using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using ATR.Web.Platform.Paging;

namespace ATR.Web.Tests;

/// <summary>The cursor's codec by itself, over a payload that is no report's: the signature, the encoding and the
/// length. RecordCursorTests has the same rules through the reports feature's payload.</summary>
[TestFixture]
public sealed class CursorCodecTests
{
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("{\"list\":\"log\",\"after\":1200}");

    /// <summary>What <paramref name="text"/> reads as, or null where it is refused, which hands out no payload.</summary>
    private static byte[]? Decode(CursorCodec cursorCodec, string? text)
    {
        var isRead = cursorCodec.TryDecode(text!, out var value);
        Assert.That(value is not null, Is.EqualTo(isRead), "a refused text hands out no payload");
        return value;
    }

    [Test]
    public void APayloadRoundTripsUnderTheKeyThatSignedIt()
    {
        var codec = new CursorCodec();
        var text = codec.Encode(Payload);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Decode(codec, text), Is.EqualTo(Payload));
            Assert.That(text, Does.Match("^[A-Za-z0-9_-]+\\.[A-Za-z0-9_-]+$"), "URL-safe without escaping");
        }
    }

    [Test]
    public void TheCursorIsThePayloadAndItsHmacSha256InBase64Url() =>
        Assert.That(new CursorCodec(Key).Encode(Payload), Is.EqualTo(
            Base64Url.EncodeToString(Payload) + "." + Base64Url.EncodeToString(HMACSHA256.HashData(Key, Payload))));

    [Test]
    public void TwoCodecsDrawTwoKeysSoOneDoesNotAcceptTheOthersCursor() =>
        Assert.That(Decode(new CursorCodec(), new CursorCodec().Encode(Payload)), Is.Null);

    [Test]
    public void AChangedPayloadOrSignatureByteIsRejected()
    {
        var codec = new CursorCodec(Key);
        var text = codec.Encode(Payload);
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        string Flip(int index) => text[..index] + (text[index] == 'A' ? 'B' : 'A') + text[(index + 1)..];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Decode(codec, text), Is.EqualTo(Payload), "control: the unchanged cursor decodes");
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
    public void AStringOutsideTheFormIsRejected(string text) => Assert.That(Decode(new CursorCodec(Key), text), Is.Null);

    private static string Sign(byte[] payload) =>
        Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(HMACSHA256.HashData(Key, payload));

    [Test]
    public void TheLongestPayloadFillsTheLengthAndReadsBack()
    {
        var codec = new CursorCodec(Key);
        var payload = Enumerable.Range(0, CursorCodec.MaxPayloadLength).Select(i => (byte)i).ToArray();
        var text = codec.Encode(payload);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(text, Has.Length.EqualTo(CursorCodec.MaxLength));
            Assert.That(Decode(codec, text), Is.EqualTo(payload));
            Assert.That(Decode(codec, codec.Encode([7])), Is.EqualTo(new byte[] { 7 }), "the shortest payload");
        }
    }

    [TestCase(0)]
    [TestCase(CursorCodec.MaxPayloadLength + 1)]
    [TestCase(1000)]
    public void APayloadTheCodecWouldNotReadBackIsNotIssued(int length) =>
        Assert.That(() => new CursorCodec(Key).Encode(new byte[length]), Throws.ArgumentException);

    [Test]
    public void ACursorOverTheLengthIsRejectedThoughItsSignatureMatches()
    {
        // Signed here with the codec's key, since the codec does not issue one.
        var tooLong = Sign(new byte[CursorCodec.MaxPayloadLength + 1]);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(tooLong, Has.Length.GreaterThan(CursorCodec.MaxLength));
            Assert.That(Decode(new CursorCodec(Key), tooLong), Is.Null);
        }
    }

    [Test]
    public void ASignedEmptyPayloadIsRejected() =>
        Assert.That(Decode(new CursorCodec(Key), Sign([])), Is.Null);
}
