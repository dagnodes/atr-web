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

    private static IEnumerable<JsonElement> Descendants(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p => Descendants(p.Value).Prepend(p.Value)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(e => Descendants(e).Prepend(e)),
        _ => [],
    };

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
        var nodes = Descendants(_document).Where(e => e.ValueKind == JsonValueKind.Object).ToList();
        var oneOfs = nodes.Where(n => n.TryGetProperty("oneOf", out var _)).Select(n => n.GetProperty("oneOf")).ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(nodes.Where(n => n.TryGetProperty("allOf", out var _) || n.TryGetProperty("anyOf", out var _)
                                         || n.TryGetProperty("discriminator", out var _)), Is.Empty);
            Assert.That(oneOfs, Is.Not.Empty, "the nullable references emit oneOf");
            foreach (var oneOf in oneOfs)
            {
                var options = oneOf.EnumerateArray().ToList();
                Assert.That(options, Has.Count.EqualTo(2), oneOf.GetRawText());
                Assert.That(options.Count(o => o.TryGetProperty("type", out var t) && t.GetString() == "null"),
                    Is.EqualTo(1), oneOf.GetRawText());
                Assert.That(options.Count(o => o.TryGetProperty("$ref", out var _)), Is.EqualTo(1), oneOf.GetRawText());
            }

            Assert.That(_document.GetProperty("components").GetProperty("schemas").EnumerateObject().Select(s => s.Name),
                Has.None.Contains('`').And.None.Contains('<').And.None.StartsWith("IHas"));
        }
    }

    [Test]
    public void EveryResponseOfAnOperationIsItsEnvelope()
    {
        var operation = _document.GetProperty("paths").GetProperty("/api/probe/ok").GetProperty("get");
        var references = operation.GetProperty("responses").EnumerateObject().Select(r => r.Value
            .GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(operation.GetProperty("operationId").GetString(), Is.EqualTo("GetProbe"));
            Assert.That(operation.GetProperty("responses").EnumerateObject().Select(r => r.Name),
                Is.EquivalentTo(new[] { "200", "400", "404", "500", "503" }));
            Assert.That(references, Is.All.EqualTo("#/components/schemas/GetProbeResponseDTO"));
            Assert.That(_document.GetProperty("paths").EnumerateObject().Select(p => p.Name), Has.None.Contains("{**path}"),
                "the /api fallback is not described");
        }
    }
}
