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

    [Test]
    public void APayloadRoundTripsUnderTheKeyThatSignedIt()
    {
        var codec = new CursorCodec();
        var text = codec.Encode(Payload);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(codec.TryDecode(text), Is.EqualTo(Payload));
            Assert.That(text, Does.Match("^[A-Za-z0-9_-]+\\.[A-Za-z0-9_-]+$"), "URL-safe without escaping");
        }
    }

    [Test]
    public void TheCursorIsThePayloadAndItsHmacSha256InBase64Url() =>
        Assert.That(new CursorCodec(Key).Encode(Payload), Is.EqualTo(
            Base64Url.EncodeToString(Payload) + "." + Base64Url.EncodeToString(HMACSHA256.HashData(Key, Payload))));

    [Test]
    public void TwoCodecsDrawTwoKeysSoOneDoesNotAcceptTheOthersCursor() =>
        Assert.That(new CursorCodec().TryDecode(new CursorCodec().Encode(Payload)), Is.Null);

    [Test]
    public void AChangedPayloadOrSignatureByteIsRejected()
    {
        var codec = new CursorCodec(Key);
        var text = codec.Encode(Payload);
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        string Flip(int index) => text[..index] + (text[index] == 'A' ? 'B' : 'A') + text[(index + 1)..];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(codec.TryDecode(text), Is.EqualTo(Payload), "control: the unchanged cursor decodes");
            Assert.That(codec.TryDecode(Flip(2)), Is.Null, "payload byte");
            Assert.That(codec.TryDecode(Flip(dot + 2)), Is.Null, "signature byte");
        }
    }

    [TestCase("")]
    [TestCase(".")]
    [TestCase("abc")]
    [TestCase("abc.")]
    [TestCase(".abc")]
    [TestCase("a+b.c/d")]
    [TestCase("abc=.def")]
    public void AStringOutsideTheFormIsRejected(string text) => Assert.That(new CursorCodec(Key).TryDecode(text), Is.Null);

    [Test]
    public void ACursorOverTheLengthIsRejectedThoughItsSignatureMatches()
    {
        var codec = new CursorCodec(Key);
        // 150 bytes are 200 characters, and the signature's 43 with the dot bring the cursor to 244; 160 bytes pass 256.
        var longest = codec.Encode(new byte[150]);
        var tooLong = codec.Encode(new byte[160]);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(longest, Has.Length.LessThanOrEqualTo(CursorCodec.MaxLength));
            Assert.That(codec.TryDecode(longest), Is.EqualTo(new byte[150]));
            Assert.That(tooLong, Has.Length.GreaterThan(CursorCodec.MaxLength));
            Assert.That(codec.TryDecode(tooLong), Is.Null);
        }
    }
}
