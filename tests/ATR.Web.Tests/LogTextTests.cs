using System.Net;
using ATR.Web.Platform.Access;

namespace ATR.Web.Tests;

/// <summary>The allowlist a log line takes a request's method, <c>Host</c> and <c>Origin</c> through: what passes
/// as it is, and what is replaced by a marker. An API key passes none of them.</summary>
[TestFixture]
public sealed class LogTextTests
{
    private static readonly string Key = TestCredentials.ApiKey;

    [TestCase("atr-eye.localhost", "atr-eye.localhost")]
    [TestCase("ATR-EYE.localhost:28626", "ATR-EYE.localhost:28626")]
    [TestCase("127.0.0.1:443", "127.0.0.1:443")]
    [TestCase("[::1]", "[::1]")]
    [TestCase("[::1]:28626", "[::1]:28626")]
    [TestCase("", "(none)")]
    [TestCase("atr-eye.localhost:", "(not a host name)")]
    [TestCase("atr-eye.localhost:65536", "(not a host name)")]
    [TestCase("atr-eye.localhost:+1", "(not a host name)")]
    [TestCase("atr-eye..localhost", "(not a host name)")]
    [TestCase("atr_dev.localhost", "(not a host name)")]
    [TestCase("[::1", "(not a host name)")]
    [TestCase("[127.0.0.1]", "(not a host name)")]
    [TestCase("[::1]x", "(not a host name)")]
    [TestCase("a\u0007b", "(not a host name)")]
    public void AHostIsLoggedWhenItIsANameOrAnAddress(string value, string logged) =>
        Assert.That(LogText.Host(value), Is.EqualTo(logged));

    [Test]
    public void ALabelOf63CharactersPassesAndOneOf64DoesNot()
    {
        var label63 = new string('a', 63);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(LogText.Host(label63 + ".localhost"), Is.EqualTo(label63 + ".localhost"));
            Assert.That(LogText.Host("a" + label63 + ".localhost"), Is.EqualTo("(not a host name)"));
        }
    }

    [TestCase("https://atr-eye.localhost", "https://atr-eye.localhost")]
    [TestCase("http://127.0.0.1:4200", "http://127.0.0.1:4200")]
    [TestCase("null", "null")]
    [TestCase("", "(none)")]
    [TestCase("https://atr-eye.localhost/path", "(not an origin)")]
    [TestCase("ftp://atr-eye.localhost", "(not an origin)")]
    [TestCase("atr-eye.localhost", "(not an origin)")]
    public void AnOriginIsLoggedWhenItsHostPasses(string value, string logged) =>
        Assert.That(LogText.Origin(value), Is.EqualTo(logged));

    /// <summary>The address is logged as it is, and an IPv4 client of an IPv6 socket as the firewall names it.</summary>
    [TestCase("203.0.113.7", "203.0.113.7")]
    [TestCase("127.0.0.1", "127.0.0.1")]
    [TestCase("::ffff:203.0.113.7", "203.0.113.7")]
    [TestCase("2001:db8::7", "2001:db8::7")]
    [TestCase(null, "(no address)")]
    public void AClientsAddressIsLoggedAsItIs(string? address, string logged) =>
        Assert.That(LogText.ClientAddress(address is null ? null : IPAddress.Parse(address)), Is.EqualTo(logged));

    [TestCase("GET", "GET")]
    [TestCase("DELETE", "DELETE")]
    [TestCase("get", "(another method)")]
    [TestCase("PROPFIND", "(another method)")]
    public void AMethodIsLoggedWhenItIsOneOfHttpsOwn(string value, string logged) =>
        Assert.That(LogText.Method(value), Is.EqualTo(logged));

    /// <summary>A key, its secret alone, or either without the characters a host name does not hold: the secret's
    /// 64 characters are one label longer than a DNS name allows.</summary>
    [Test]
    public void AKeyPassesNoneOfThem()
    {
        string[] values = [Key, Key[13..], Key.Replace('_', 'a'), Key[13..].Replace('_', 'a')];
        foreach (var value in values)
        {
            using (Assert.EnterMultipleScope())
            {
                Assert.That(LogText.Host(value), Is.EqualTo("(not a host name)"), value);
                Assert.That(LogText.Host(value + ":443"), Is.EqualTo("(not a host name)"), value);
                Assert.That(LogText.Origin("https://" + value), Is.EqualTo("(not an origin)"), value);
                Assert.That(LogText.Method(value), Is.EqualTo("(another method)"), value);
            }
        }
    }
}
