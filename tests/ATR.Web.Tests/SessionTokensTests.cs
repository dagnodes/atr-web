using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using ATR.Web.Platform.Access;

namespace ATR.Web.Tests;

/// <summary>The session cookie's value: what is written reads back, and nothing else reads.</summary>
[TestFixture]
public sealed class SessionTokensTests
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    private static readonly DateTimeOffset SignedIn = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);
    private const string KeyId = "c2Vzc2lvbi1rZXktaWQtMQ";
    private static readonly SessionTicket Ticket = new("0a1b2c3d", KeyId, SignedIn, SignedIn.AddDays(16));

    private static string Sign(byte[] key, string json)
    {
        var payload = Encoding.UTF8.GetBytes(json);
        byte[] labelled = [.. "atr-webui session v1\n"u8, .. payload];
        return Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(HMACSHA256.HashData(key, labelled));
    }

    /// <summary>What <paramref name="text"/> reads as, or null where it is refused, which hands out no ticket.</summary>
    private static SessionTicket? Read(SessionTokens sessionTokens, string? text)
    {
        var isRead = sessionTokens.TryRead(text, out var value);
        Assert.That(value is not null, Is.EqualTo(isRead), "a refused text hands out no ticket");
        return value;
    }

    [Test]
    public void ATicketReadsBackInWholeSeconds()
    {
        var tokens = new SessionTokens(Key);
        var token = tokens.Write(Ticket with { IssuedAt = Ticket.IssuedAt.AddMilliseconds(999) });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Read(tokens, token), Is.EqualTo(Ticket));
            // The longest token the service writes, with both times in their last year, is one it reads.
            var last = new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero);
            var longest = tokens.Write(new SessionTicket("0a1b2c3d", TestCredentials.IdOf(TestCredentials.ApiKey), last, last));
            Assert.That(longest, Has.Length.LessThan(SessionTokens.MaxLength));
            Assert.That(Read(tokens, longest)?.IssuedAt, Is.EqualTo(last));
            Assert.That(token, Does.Match("^[A-Za-z0-9_-]+\\.[A-Za-z0-9_-]+$"), "a cookie value without quoting");
        }
    }

    [Test]
    public void TheTestSignsAsTheServiceDoes()
    {
        var json = $$"""{"v":1,"k":"0a1b2c3d","h":"{{KeyId}}","i":{{SignedIn.ToUnixTimeSeconds()}},"t":{{Ticket.IssuedAt.ToUnixTimeSeconds()}}}""";
        Assert.That(Sign(Key, json), Is.EqualTo(new SessionTokens(Key).Write(Ticket)));
    }

    [Test]
    public void ATokenOfAnotherKeyOrAChangedTokenDoesNotRead()
    {
        var tokens = new SessionTokens(Key);
        var token = tokens.Write(Ticket);
        var dot = token.IndexOf('.', StringComparison.Ordinal);
        var later = tokens.Write(Ticket with { IssuedAt = Ticket.IssuedAt.AddDays(1) });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Read(new SessionTokens(RandomNumberGenerator.GetBytes(32)), token), Is.Null, "another key");
            Assert.That(Read(tokens, later[..later.IndexOf('.', StringComparison.Ordinal)] + token[dot..]), Is.Null,
                "another payload under this signature");
            Assert.That(Read(tokens, token[..dot]), Is.Null, "no signature");
            Assert.That(Read(tokens, token[..(dot + 1)]), Is.Null, "an empty signature");
            Assert.That(Read(tokens, token + "A"), Is.Null);
            Assert.That(Read(tokens, "." + token[(dot + 1)..]), Is.Null);
            Assert.That(Read(tokens, ""), Is.Null);
            Assert.That(Read(tokens, null), Is.Null);
            Assert.That(Read(tokens, "not a token"), Is.Null);
            Assert.That(Read(tokens, new string('A', SessionTokens.MaxLength) + "." + token[(dot + 1)..]), Is.Null);
        }
    }

    /// <summary>A signature made with the session key for another purpose is not a session: the label is part of
    /// what is signed.</summary>
    [Test]
    public void ASignatureWithoutTheLabelDoesNotRead()
    {
        var payload = Encoding.UTF8.GetBytes($$"""{"v":1,"k":"0a1b2c3d","h":"{{KeyId}}","i":{{SignedIn.ToUnixTimeSeconds()}},"t":{{SignedIn.ToUnixTimeSeconds()}}}""");
        var token = Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(HMACSHA256.HashData(Key, payload));
        Assert.That(Read(new SessionTokens(Key), token), Is.Null);
    }

    [TestCase("""{"v":2,"k":"0a1b2c3d","h":"id","i":10,"t":20}""", Description = "another version")]
    [TestCase("""{"v":1,"h":"id","i":10,"t":20}""", Description = "no key prefix")]
    [TestCase("""{"v":1,"k":"0a1b2c3d","i":10,"t":20}""", Description = "no key id")]
    [TestCase("""{"v":1,"k":"0a1b2c3d","h":"id","i":20,"t":10}""", Description = "issued before it was signed in")]
    [TestCase("""{"v":1,"k":"0a1b2c3d","h":"id","i":-1,"t":20}""")]
    [TestCase("""{"v":1,"k":"0a1b2c3d","h":"id","i":10,"t":253402300800}""", Description = "past the last representable second")]
    [TestCase("""{"v":1,"k":"0a1b2c3d","h":"id","i":"10","t":20}""", Description = "a number as a string")]
    [TestCase("""{"v":1,"k":"0a1b2c3d","h":"id","i":10,"t":20,"admin":true}""", Description = "a member the token does not have")]
    [TestCase("""[1,"0a1b2c3d","id",10,20]""")]
    [TestCase("null")]
    public void ASignedPayloadOutsideTheFormDoesNotRead(string json) =>
        Assert.That(Read(new SessionTokens(Key), Sign(Key, json)), Is.Null);

    /// <summary>The control for the cases that do not read: the same signing reads a payload in the form.</summary>
    [Test]
    public void ASignedPayloadInTheFormReads() =>
        Assert.That(Read(new SessionTokens(Key), Sign(Key, """{"v":1,"k":"0a1b2c3d","h":"id","i":10,"t":20}""")),
            Is.EqualTo(new SessionTicket("0a1b2c3d", "id", DateTimeOffset.FromUnixTimeSeconds(10),
                DateTimeOffset.FromUnixTimeSeconds(20))));

    [Test]
    public void AKeyUnder32BytesIsRefused() =>
        Assert.That(() => new SessionTokens(new byte[31]), Throws.ArgumentException);
}
