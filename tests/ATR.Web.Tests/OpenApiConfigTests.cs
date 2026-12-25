using System.Text.Json;

namespace ATR.Web.Tests;

/// <summary>
/// The JSON and OpenAPI configuration as the document shows it, over the probe envelope that carries the shared
/// report types. The snapshot of the application's own document is OpenApiSnapshotTests.
/// </summary>
[TestFixture]
[Category("Contract")]
public sealed class OpenApiConfigTests
{
    private JsonElement _document;

    [OneTimeSetUp]
    public async Task FetchAsync()
    {
        await using var host = await TestHost.StartAsync("Development", Probe.Map).ConfigureAwait(false);
        var text = await host.Client.GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative)).ConfigureAwait(false);
        using var document = JsonDocument.Parse(text);
        _document = document.RootElement.Clone();
    }

    private JsonElement Schema(string name) => _document.GetProperty("components").GetProperty("schemas").GetProperty(name);

    [Test]
    public void AnEnumIsTheNamesOfItsMembers()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Enum("AtrReportVerdict"), Is.EqualTo(new[]
            {
                "Clean", "Attention", "Unreadable", "UsageError", "Failed", "NotCollected", "Malformed",
            }));
            Assert.That(Enum("AtrRecordSeverity"), Is.EqualTo(new[] { "Ok", "Info", "Attention", "Unreadable" }));
            Assert.That(Enum("AtrReportKind"), Is.EqualTo(new[] { "Records", "Text" }));
            Assert.That(Enum("AtrSnapshotErrorCode"), Is.EqualTo(new[]
            {
                "StreamMalformed", "StreamTooLarge", "ExitFoldMismatch", "MetaMissing", "ExitUnreadable", "TimedOut",
            }));
        }

        IEnumerable<string?> Enum(string name) => Schema(name).GetProperty("enum").EnumerateArray().Select(v => v.GetString());
    }

    /// <summary>A member the service always sends is required in the document, so the generated client reads it
    /// without a fallback; the counts as a whole stay optional, since a report without a reading has none.</summary>
    [Test]
    public void WhatTheServiceAlwaysSendsIsRequired()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Required("AtrReportSummary"), Is.EqualTo(new[] { "name", "kind", "verdict", "stale" }));
            Assert.That(Required("AtrRecordSeverityCounts"), Is.EqualTo(new[] { "ok", "info", "attention", "unreadable" }));
            Assert.That(Required("AtrRecord"), Does.Contain("severity").And.Not.Contain("severityRaw"));
        }

        IEnumerable<string?> Required(string name) =>
            Schema(name).GetProperty("required").EnumerateArray().Select(v => v.GetString());
    }

    [Test]
    public void ATimestampIsADateTimeStringAndANumberIsAnIntegerAlone()
    {
        var observedAt = Schema("AtrRecord").GetProperty("properties").GetProperty("observedAt");
        var ok = Schema("AtrRecordSeverityCounts").GetProperty("properties").GetProperty("ok");
        using (Assert.EnterMultipleScope())
        {
            Assert.That((observedAt.GetProperty("type").GetString(), observedAt.GetProperty("format").GetString()),
                Is.EqualTo(("string", "date-time")));
            Assert.That(ok.GetProperty("type").ValueKind, Is.EqualTo(JsonValueKind.String), "not integer|string");
            Assert.That(ok.GetProperty("type").GetString(), Is.EqualTo("integer"));
            Assert.That(ok.TryGetProperty("pattern", out var _), Is.False);
        }
    }

    [Test]
    public void TheDocumentHoldsNoInheritanceAndOnlyTheNullableOneOf()
    {
        using (Assert.EnterMultipleScope())
        {
            OpenApiDocuments.AssertConcreteSchemasOnly(_document);
        }
    }

    [Test]
    public void EveryResponseOfAnOperationIsItsEnvelope()
    {
        var operation = _document.GetProperty("paths").GetProperty("/api/probe/ok").GetProperty("get");
        var references = OpenApiDocuments.ResponseSchemas(operation);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(operation.GetProperty("operationId").GetString(), Is.EqualTo("GetProbe"));
            Assert.That(operation.GetProperty("responses").EnumerateObject().Select(r => r.Name),
                Is.EquivalentTo(new[] { "200", "400", "401", "403", "404", "410", "429", "500", "503" }));
            Assert.That(references, Is.All.EqualTo("#/components/schemas/GetProbeResponse"));
            Assert.That(_document.GetProperty("paths").EnumerateObject().Select(p => p.Name), Has.None.Contains("{**path}"),
                "the /api fallback is not described");
        }
    }
}
