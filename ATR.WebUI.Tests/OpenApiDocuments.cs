using System.Text.Json;

namespace ATR.WebUI.Tests;

/// <summary>Shape checks shared by the OpenAPI tests.</summary>
internal static class OpenApiDocuments
{
    public static IEnumerable<JsonElement> Descendants(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p => Descendants(p.Value).Prepend(p.Value)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(e => Descendants(e).Prepend(e)),
        _ => [],
    };

    /// <summary>Asserts CLAUDE.md's "no abstraction crosses the REST boundary": no <c>allOf</c>, <c>anyOf</c> or
    /// discriminator, every <c>oneOf</c> the nullable pair, and no generic or interface schema name.</summary>
    public static void AssertConcreteSchemasOnly(JsonElement document)
    {
        var nodes = Descendants(document).Where(e => e.ValueKind == JsonValueKind.Object).ToList();
        var oneOfs = nodes.Where(n => n.TryGetProperty("oneOf", out _)).Select(n => n.GetProperty("oneOf")).ToList();
        Assert.That(nodes.Where(n => n.TryGetProperty("allOf", out _) || n.TryGetProperty("anyOf", out _)
                                     || n.TryGetProperty("discriminator", out _)), Is.Empty);
        Assert.That(oneOfs, Is.Not.Empty, "the nullable references emit oneOf");
        foreach (var oneOf in oneOfs)
        {
            var options = oneOf.EnumerateArray().ToList();
            Assert.That(options, Has.Count.EqualTo(2), oneOf.GetRawText());
            Assert.That(options.Count(o => o.TryGetProperty("type", out var t) && t.GetString() == "null"),
                Is.EqualTo(1), oneOf.GetRawText());
            Assert.That(options.Count(o => o.TryGetProperty("$ref", out _)), Is.EqualTo(1), oneOf.GetRawText());
        }

        Assert.That(document.GetProperty("components").GetProperty("schemas").EnumerateObject().Select(s => s.Name),
            Has.None.Contains('`').And.None.Contains('<').And.None.StartsWith("IHas"));
    }

    /// <summary>The schema reference of every response the operation declares.</summary>
    public static IEnumerable<string?> ResponseSchemas(JsonElement operation) =>
        operation.GetProperty("responses").EnumerateObject().Select(r => r.Value
            .GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());
}
