using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using ATR.WebUI.ServiceInterface.Access;

namespace ATR.WebUI.Tests;

/// <summary>The session cookie's value: what is written reads back, and nothing else reads.</summary>
[TestFixture]
public sealed class SessionTokensTests
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    private static readonly DateTimeOffset SignedIn = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);
    private static readonly SessionTicket Ticket = new("0a1b2c3d", SignedIn, SignedIn.AddDays(16));

    private static string Sign(byte[] key, string json)
    {
        var payload = Encoding.UTF8.GetBytes(json);
        byte[] labelled = [.. "atr-webui session v1\n"u8, .. payload];
        return Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(HMACSHA256.HashData(key, labelled));
    }

    [Test]
    public void ATicketReadsBackInWholeSeconds()
    {
        var tokens = new SessionTokens(Key);
        var token = tokens.Write(Ticket with { RenewedAt = Ticket.RenewedAt.AddMilliseconds(999) });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(tokens.TryRead(token), Is.EqualTo(Ticket));
            Assert.That(token, Has.Length.LessThan(SessionTokens.MaxLength / 2));
            Assert.That(token, Does.Match("^[A-Za-z0-9_-]+\\.[A-Za-z0-9_-]+$"), "a cookie value without quoting");
        }
    }

    [Test]
    public void TheTestSignsAsTheServiceDoes()
    {
        var json = $$"""{"v":1,"k":"0a1b2c3d","i":{{SignedIn.ToUnixTimeSeconds()}},"r":{{Ticket.RenewedAt.ToUnixTimeSeconds()}}}""";
        Assert.That(Sign(Key, json), Is.EqualTo(new SessionTokens(Key).Write(Ticket)));
    }

    [Test]
    public void ATokenOfAnotherKeyOrAChangedTokenDoesNotRead()
    {
        var tokens = new SessionTokens(Key);
        var token = tokens.Write(Ticket);
        var dot = token.IndexOf('.', StringComparison.Ordinal);
        var later = tokens.Write(Ticket with { RenewedAt = Ticket.RenewedAt.AddDays(1) });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(new SessionTokens(RandomNumberGenerator.GetBytes(32)).TryRead(token), Is.Null, "another key");
            Assert.That(tokens.TryRead(later[..later.IndexOf('.', StringComparison.Ordinal)] + token[dot..]), Is.Null,
                "another payload under this signature");
            Assert.That(tokens.TryRead(token[..dot]), Is.Null, "no signature");
            Assert.That(tokens.TryRead(token[..(dot + 1)]), Is.Null, "an empty signature");
            Assert.That(tokens.TryRead(token + "A"), Is.Null);
            Assert.That(tokens.TryRead("." + token[(dot + 1)..]), Is.Null);
            Assert.That(tokens.TryRead(""), Is.Null);
            Assert.That(tokens.TryRead(null), Is.Null);
            Assert.That(tokens.TryRead("not a token"), Is.Null);
            Assert.That(tokens.TryRead(new string('A', SessionTokens.MaxLength) + "." + token[(dot + 1)..]), Is.Null);
        }
    }

    /// <summary>A signature made with the session key for another purpose is not a session: the label is part of
    /// what is signed.</summary>
    [Test]
    public void ASignatureWithoutTheLabelDoesNotRead()
    {
        var payload = Encoding.UTF8.GetBytes($$"""{"v":1,"k":"0a1b2c3d","i":{{SignedIn.ToUnixTimeSeconds()}},"r":{{SignedIn.ToUnixTimeSeconds()}}}""");
        var token = Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(HMACSHA256.HashData(Key, payload));
        Assert.That(new SessionTokens(Key).TryRead(token), Is.Null);
    }

    [TestCase("""{"v":2,"k":"0a1b2c3d","i":10,"r":20}""", Description = "another version")]
    [TestCase("""{"v":1,"i":10,"r":20}""", Description = "no key prefix")]
    [TestCase("""{"v":1,"k":"0a1b2c3d","i":20,"r":10}""", Description = "renewed before it was signed in")]
    [TestCase("""{"v":1,"k":"0a1b2c3d","i":-1,"r":20}""")]
    [TestCase("""{"v":1,"k":"0a1b2c3d","i":10,"r":253402300800}""", Description = "past the last representable second")]
    [TestCase("""{"v":1,"k":"0a1b2c3d","i":"10","r":20}""", Description = "a number as a string")]
    [TestCase("""{"v":1,"k":"0a1b2c3d","i":10,"r":20,"admin":true}""", Description = "a member the token does not have")]
    [TestCase("""[1,"0a1b2c3d",10,20]""")]
    [TestCase("null")]
    public void ASignedPayloadOutsideTheFormDoesNotRead(string json) =>
        Assert.That(new SessionTokens(Key).TryRead(Sign(Key, json)), Is.Null);

    [Test]
    public void AKeyUnder32BytesIsRefused() =>
        Assert.That(() => new SessionTokens(new byte[31]), Throws.ArgumentException);
}
