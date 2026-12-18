using System.Text.Json;

namespace ATR.Web.Tests;

/// <summary>
/// The application's OpenAPI document is the committed <c>src/ATR.Web.Client/openapi.json</c>, from which
/// <c>ng-openapi-gen</c> generates each Angular library's <c>src/api/</c>. With <c>UPDATE_OPENAPI=1</c> the test writes
/// the file instead; <c>./verify.sh api</c> does that and regenerates the clients.
/// </summary>
[TestFixture]
[Category("Contract")]
public sealed class OpenApiSnapshotTests
{
    private static readonly string[] Operations =
    [
        "GetAtrOverview", "ListAtrReports", "GetAtrReport", "QueryAtrReportRecords", "CreateSession", "DeleteSession",
    ];

    // The session's sign-in and sign-out; every other operation reads.
    private static readonly string[] SessionOperations = ["post CreateSession", "delete DeleteSession"];

    private static string SnapshotPath => Path.Combine(RepositoryPaths.Root, "src", "ATR.Web.Client", "openapi.json");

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
            Assert.That(operations.Where(o => o.Method != "get")
                    .Select(o => o.Method + " " + o.Operation.GetProperty("operationId").GetString()),
                Is.EquivalentTo(SessionOperations), "the API reads, apart from the session");
            Assert.That(operations.Select(o => o.Operation.GetProperty("operationId").GetString()), Is.EquivalentTo(Operations));
            foreach (var (_, operation) in operations)
            {
                var envelope = "#/components/schemas/" + operation.GetProperty("operationId").GetString() + "ResponseDTO";
                Assert.That(OpenApiDocuments.ResponseSchemas(operation), Is.All.EqualTo(envelope));
            }
        }
    }

    /// <summary>Either credential reads every operation, and the session's own two need none.</summary>
    [Test]
    public void TheDocumentStatesWhichOperationsNeedACredential()
    {
        var schemes = _document.GetProperty("components").GetProperty("securitySchemes");
        var open = _document.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject().Select(method => method.Value))
            .Where(operation => operation.TryGetProperty("security", out _))
            .ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(string.Concat(_document.GetProperty("security").GetRawText().Where(c => !char.IsWhiteSpace(c))),
                Is.EqualTo("""[{"ApiKey":[]},{"Session":[]}]"""));
            Assert.That((schemes.GetProperty("ApiKey").GetProperty("in").GetString(),
                schemes.GetProperty("ApiKey").GetProperty("name").GetString()), Is.EqualTo(("header", "X-Api-Key")));
            Assert.That((schemes.GetProperty("Session").GetProperty("in").GetString(),
                schemes.GetProperty("Session").GetProperty("name").GetString()), Is.EqualTo(("cookie", "__Host-atr-session")));
            Assert.That(open.Select(o => o.GetProperty("operationId").GetString()),
                Is.EquivalentTo(new[] { "CreateSession", "DeleteSession" }));
            Assert.That(open.Select(o => o.GetProperty("security").GetArrayLength()), Is.All.Zero);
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
            Assert.That(parameters["severity"].GetProperty("$ref").GetString(), Is.EqualTo("#/components/schemas/AtrRecordSeverity"));
            Assert.That(parameters["cursor"].GetProperty("maxLength").GetInt32(), Is.EqualTo(256));
            Assert.That(parameters["snapshot"].GetProperty("pattern").GetString(), Is.EqualTo("^[0-9]{8}T[0-9]{6}Z$"));
        }
    }
}
