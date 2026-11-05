using System.Text.Json;

namespace ATR.WebUI.Tests;

/// <summary>
/// The application's OpenAPI document is the committed <c>ATR.WebUI.Client/openapi.json</c>, from which
/// <c>ng-openapi-gen</c> generates <c>src/api/</c>. With <c>UPDATE_OPENAPI=1</c> the test writes the file instead;
/// <c>./verify.sh api</c> does that and regenerates the client.
/// </summary>
[TestFixture]
[Category("Contract")]
public sealed class OpenApiSnapshotTests
{
    private static readonly string[] Operations = ["GetAtrOverview", "ListAtrReports", "GetAtrReport", "QueryAtrReportRecords"];

    private static string SnapshotPath => Path.Combine(RepositoryPaths.Root, "ATR.WebUI.Client", "openapi.json");

    private string _text = null!;
    private JsonElement _document;

    [OneTimeSetUp]
    public async Task FetchAsync()
    {
        await using var host = await TestHost.StartAsync("Development").ConfigureAwait(false);
        _text = await host.Client.GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative)).ConfigureAwait(false);
        using var document = JsonDocument.Parse(_text);
        _document = document.RootElement.Clone();
    }

    [Test]
    public async Task TheDocumentIsTheCommittedSnapshot()
    {
        var text = _text.ReplaceLineEndings("\n").TrimEnd('\n') + "\n";
        if (Environment.GetEnvironmentVariable("UPDATE_OPENAPI") == "1")
        {
            await File.WriteAllTextAsync(SnapshotPath, text).ConfigureAwait(false);
            Assert.Pass("wrote " + SnapshotPath);
        }

        var committed = await File.ReadAllTextAsync(SnapshotPath).ConfigureAwait(false);
        Assert.That(text, Is.EqualTo(committed), "the API changed; run ./verify.sh api and commit the result");
    }

    [Test]
    public void TheDocumentHoldsConcreteSchemasOnly()
    {
        using (Assert.EnterMultipleScope())
        {
            OpenApiDocuments.AssertConcreteSchemasOnly(_document);
        }
    }

    [Test]
    public void EveryOperationAnswersEveryStatusWithItsEnvelope()
    {
        var operations = _document.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject().Select(method => (Method: method.Name, Operation: method.Value)))
            .ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(operations.Select(o => o.Method), Is.All.EqualTo("get"), "the API is read-only");
            Assert.That(operations.Select(o => o.Operation.GetProperty("operationId").GetString()), Is.EquivalentTo(Operations));
            foreach (var (_, operation) in operations)
            {
                var envelope = "#/components/schemas/" + operation.GetProperty("operationId").GetString() + "ResponseDTO";
                Assert.That(OpenApiDocuments.ResponseSchemas(operation), Is.All.EqualTo(envelope));
            }
        }
    }

    [Test]
    public void TheRecordsParametersAreDescribedByTheTypesTheyAccept()
    {
        var parameters = _document.GetProperty("paths").GetProperty("/api/reports/{report}/records").GetProperty("get")
            .GetProperty("parameters").EnumerateArray()
            .ToDictionary(p => p.GetProperty("name").GetString()!, p => p.GetProperty("schema"));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(parameters.Keys, Is.EquivalentTo(new[] { "report", "limit", "severity", "cursor", "snapshot" }));
            Assert.That(parameters["limit"].GetProperty("type").GetString(), Is.EqualTo("integer"));
            Assert.That((parameters["limit"].GetProperty("minimum").GetInt32(), parameters["limit"].GetProperty("maximum").GetInt32(),
                parameters["limit"].GetProperty("default").GetInt32()), Is.EqualTo((1, 100, 50)));
            Assert.That(parameters["severity"].GetProperty("$ref").GetString(), Is.EqualTo("#/components/schemas/AtrSeverity"));
            Assert.That(parameters["cursor"].GetProperty("maxLength").GetInt32(), Is.EqualTo(256));
            Assert.That(parameters["snapshot"].GetProperty("pattern").GetString(), Is.EqualTo("^[0-9]{8}T[0-9]{6}Z$"));
        }
    }
}
