using ATR.WebUI.ServiceInterface.Access;

namespace ATR.WebUI.Tests;

/// <summary>The key file's form and the lookup of a presented key.</summary>
[TestFixture]
public sealed class ApiKeyStoreTests
{
    private static readonly string Key = TestCredentials.NewKey();
    private static readonly string Other = TestCredentials.NewKey();

    private static ApiKeyStore Store(params string[] lines) => ApiKeyStore.Parse(string.Join('\n', lines) + "\n");

    [Test]
    public void AKeyOfTheFileIsFoundByItsWholeText()
    {
        var store = Store("# written by install.sh", "", TestCredentials.Line("admin", Key), TestCredentials.Line("ci", Other));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Key, Has.Length.EqualTo(ApiKeyStore.KeyLength));
            Assert.That(store.Find(Key)?.Name, Is.EqualTo("admin"));
            Assert.That(store.Find(Other)?.Prefix, Is.EqualTo(TestCredentials.PrefixOf(Other)));
            Assert.That(store.Entries.Select(entry => entry.Name), Is.EqualTo(new[] { "admin", "ci" }));
            Assert.That(store.FindByPrefix(TestCredentials.PrefixOf(Key))?.Id, Is.EqualTo(TestCredentials.IdOf(Key)));
            Assert.That(store.FindByPrefix(TestCredentials.PrefixOf(Other))?.Id, Is.Not.EqualTo(TestCredentials.IdOf(Key)));
            Assert.That(store.FindByPrefix("00000000"), Is.Null);
        }
    }

    [Test]
    public void AKeyThatDiffersInOneCharacterIsNotFound()
    {
        var store = Store(TestCredentials.Line("admin", Key));
        var last = Key[^1] == 'A' ? 'B' : 'A';
        using (Assert.EnterMultipleScope())
        {
            Assert.That(store.Find(Key[..^1] + last), Is.Null, "another secret under a known prefix");
            Assert.That(store.Find(Other), Is.Null, "a well-formed key the file does not hold");
            // The prefix of one key with the secret of another: the hash covers the whole key.
            Assert.That(store.Find(Other[..13] + Key[13..]), Is.Null);
        }
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("atr.")]
    [TestCase("ATR.PREFIX.SECRET")]
    public void TextOutsideTheKeyFormIsNotFound(string? presented)
    {
        var store = Store(TestCredentials.Line("admin", Key));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(store.Find(presented), Is.Null);
            Assert.That(ApiKeyStore.PrefixOf(presented), Is.Null);
        }
    }

    [Test]
    public void AKeyWithAnyCharacterOutsideItsFormHasNoPrefix()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ApiKeyStore.PrefixOf(Key), Is.EqualTo(TestCredentials.PrefixOf(Key)));
            Assert.That(ApiKeyStore.PrefixOf(Key + "A"), Is.Null, "too long");
            Assert.That(ApiKeyStore.PrefixOf(Key[..^1]), Is.Null, "too short");
            Assert.That(ApiKeyStore.PrefixOf("ATR" + Key[3..]), Is.Null, "scheme in upper case");
            Assert.That(ApiKeyStore.PrefixOf(Key[..4] + "ABCDEF12" + Key[12..]), Is.Null, "prefix in upper case");
            Assert.That(ApiKeyStore.PrefixOf(Key[..12] + "_" + Key[13..]), Is.Null, "no dot after the prefix");
            Assert.That(ApiKeyStore.PrefixOf(Key[..^1] + "="), Is.Null, "padding in the secret");
            Assert.That(ApiKeyStore.PrefixOf(Key[..^1] + "\n"), Is.Null, "a line end in the secret");
        }
    }

    [Test]
    public void AFileWithoutAKeyIsRefused()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(() => ApiKeyStore.Parse(""), Throws.TypeOf<FormatException>().With.Message.Contains("does not hold a key"));
            Assert.That(() => ApiKeyStore.Parse("# no key yet\n\n"), Throws.TypeOf<FormatException>());
        }
    }

    [Test]
    public void ALineOutsideTheFormIsRefusedByItsNumberAndNotItsContent()
    {
        var good = TestCredentials.Line("admin", Key);
        var (name, prefix, hash) = (good.Split(' ')[0], good.Split(' ')[1], good.Split(' ')[2]);
        string[] bad =
        [
            $"{name} {prefix}",
            $"{name}  {prefix} {hash}",
            $"{name} {prefix} {hash} extra",
            $"{name} {prefix} {hash}\r",
            $" {name} {prefix} {hash}",
            $"{name}\t{prefix}\t{hash}",
            $"na/me {prefix} {hash}",
            $"{new string('n', 65)} {prefix} {hash}",
            $"{name} {prefix.ToUpperInvariant()}x {hash}",
            $"{name} {prefix[..7]} {hash}",
            $"{name} {prefix} {hash[..63]}",
            $"{name} {prefix} {hash[..63]}G",
            Key,
        ];
        using (Assert.EnterMultipleScope())
        {
            foreach (var line in bad)
            {
                var thrown = Assert.Throws<FormatException>(() => Store(TestCredentials.Line("ci", Other), line), line);
                Assert.That(thrown!.Message, Does.StartWith("Line 2 ").And.Not.Contain(hash[..16]).And.Not.Contain(Key[13..]));
            }
        }
    }

    [Test]
    public void ANameOrAPrefixGivenTwiceIsRefused()
    {
        var line = TestCredentials.Line("admin", Key);
        var samePrefix = "ci " + line[(line.IndexOf(' ', StringComparison.Ordinal) + 1)..];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(() => Store(line, TestCredentials.Line("admin", Other)),
                Throws.TypeOf<FormatException>().With.Message.StartWith("Line 2 "));
            Assert.That(() => Store(line, samePrefix), Throws.TypeOf<FormatException>().With.Message.StartWith("Line 2 "));
        }
    }
}
