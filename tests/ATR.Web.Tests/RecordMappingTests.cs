using System.Text;
using ATR.Web.ServiceInterface.Records;
using ATR.Web.ServiceModel.Types;
using DagNodes.ATR.Contracts.Records;

namespace ATR.Web.Tests;

[TestFixture]
public sealed class RecordMappingTests
{
    private static Dictionary<string, byte[]> Row(params (string Column, string Wire)[] overrides)
    {
        var header = string.Join('\t', RecordStream.CanonicalColumns);
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["observed-at"] = "2026-11-05T12:00:04Z",
            ["occurred-at"] = "",
            ["code"] = "MSG-A7Z4",
            ["record-id"] = "e5478a38a588f53f",
            ["severity"] = "attention",
            ["finding"] = "mode-drift",
            ["subject-type"] = "directory",
            ["operator"] = "",
            ["item"] = "",
            ["subject"] = "/opt/ai-tools/bin",
            ["detail"] = "mode 0775",
        };
        foreach (var (column, wire) in overrides)
        {
            values[column] = wire;
        }

        var line = string.Join('\t', RecordStream.CanonicalColumns.Select(c => values[c]));
        return RecordStream.Read(Encoding.ASCII.GetBytes(header + "\n" + line + "\n")).Single();
    }

    [Test]
    public void AUtf8RowMapsWithoutCompanionValues()
    {
        var info = RecordMapping.ToRecord(Row()).Record;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(info.ObservedAt, Is.EqualTo(new DateTimeOffset(2026, 11, 5, 12, 0, 4, TimeSpan.Zero)));
            Assert.That(info.OccurredAt, Is.Null);
            Assert.That(info.Severity, Is.EqualTo(AtrRecordSeverity.Attention));
            Assert.That(info.SeverityRaw, Is.Null);
            Assert.That(info.Operator, Is.Null, "an empty operator is a host-wide row");
            Assert.That(info.Item, Is.Empty);
            Assert.That(info.Subject.Text, Is.EqualTo("/opt/ai-tools/bin"));
            Assert.That(info.Subject.RawBase64, Is.Null);
        }
    }

    [Test]
    public void BytesThatAreNotUtf8TravelAsBase64BesideTheirLossyText()
    {
        var info = RecordMapping.ToRecord(Row(("operator", @"null\xff.pointer"), ("item", @"caf\\xc3\tk"),
            ("subject", @"/srv/caf\xe9"))).Record;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(info.Operator!.Text, Is.EqualTo("null�.pointer"));
            Assert.That(info.Operator.RawBase64, Is.EqualTo(Convert.ToBase64String([.. "null"u8, 0xff, .. ".pointer"u8])));
            Assert.That(info.Item.Select(c => c.Text), Is.EqualTo(new[] { "caf�", "k" }));
            Assert.That(info.Item[0].RawBase64, Is.EqualTo(Convert.ToBase64String([0x63, 0x61, 0x66, 0xc3])));
            Assert.That(info.Item[1].RawBase64, Is.Null);
            Assert.That(info.Subject.RawBase64, Is.EqualTo(Convert.ToBase64String([.. "/srv/caf"u8, 0xe9])));
        }
    }

    [Test]
    public void AnUnknownSeverityReadsAsAttentionAndKeepsItsToken()
    {
        var (info, severity) = RecordMapping.ToRecord(Row(("severity", "advisory")));
        Assert.That((info.Severity, info.SeverityRaw, severity),
            Is.EqualTo((AtrRecordSeverity.Attention, "advisory", RecordSeverity.Attention)));
    }

    [TestCase("ok", RecordSeverity.Ok, AtrRecordSeverity.Ok, null)]
    [TestCase("info", RecordSeverity.Info, AtrRecordSeverity.Info, null)]
    [TestCase("attention", RecordSeverity.Attention, AtrRecordSeverity.Attention, null)]
    [TestCase("unreadable", RecordSeverity.Unreadable, AtrRecordSeverity.Unreadable, null)]
    [TestCase("OK", RecordSeverity.Attention, AtrRecordSeverity.Attention, "OK")]
    public void TheRecordAndTheFoldReadOneSeverityFromTheRow(string token, RecordSeverity stream, AtrRecordSeverity api,
        string? raw)
    {
        var (info, severity) = RecordMapping.ToRecord(Row(("severity", token)));
        Assert.That((severity, info.Severity, info.SeverityRaw), Is.EqualTo((stream, api, raw)));
    }

    [TestCase("observed-at", "")]
    [TestCase("observed-at", "2026-11-05 12:00:04")]
    [TestCase("observed-at", "2026-11-05T12:00:04+01:00")]
    [TestCase("occurred-at", "yesterday")]
    [TestCase("item", @"\t")]
    public void ARowTheWireFormatAcceptsAndTheMappingRejectsThrowsFormatException(string column, string wire)
    {
        Assert.Throws<FormatException>(() => RecordMapping.ToRecord(Row((column, wire))));
    }
}
