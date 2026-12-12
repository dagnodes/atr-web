using System.Text.Json;

namespace ATR.WebUI.Tests;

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
    public void EnumsAreCamelCaseStrings()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Schema("AtrVerdict").GetProperty("enum").EnumerateArray().Select(v => v.GetString()), Is.EqualTo(new[]
            {
                "clean", "attention", "unreadable", "usage", "failed", "notCollected", "malformed",
            }));
            Assert.That(Schema("AtrSeverity").GetProperty("enum").EnumerateArray().Select(v => v.GetString()),
                Is.EqualTo(new[] { "ok", "info", "attention", "unreadable" }));
        }
    }

    [Test]
    public void ATimestampIsADateTimeStringAndANumberIsAnIntegerAlone()
    {
        var observedAt = Schema("AtrRecordInfo").GetProperty("properties").GetProperty("observedAt");
        var ok = Schema("AtrSeverityCounts").GetProperty("properties").GetProperty("ok");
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
            Assert.That(references, Is.All.EqualTo("#/components/schemas/GetProbeResponseDTO"));
            Assert.That(_document.GetProperty("paths").EnumerateObject().Select(p => p.Name), Has.None.Contains("{**path}"),
                "the /api fallback is not described");
        }
    }
}
