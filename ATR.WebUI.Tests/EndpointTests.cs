using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace ATR.WebUI.Tests;

/// <summary>The four <c>/api</c> endpoints over the fixture runs, with the clock fixed 30 minutes after the fixtures'
/// <c>STARTED_AT</c>.</summary>
[TestFixture]
public sealed class EndpointTests
{
    private const string RunId = TemporaryRoot.FixtureRunId;
    private static readonly DateTimeOffset StartedAt = new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);

    private static Task<TestHost> StartAsync(string root, FakeTimeProvider? time = null) =>
        TestHost.StartAsync("Production", configure: builder =>
        {
            builder.Configuration["Snapshots:Root"] = root;
            builder.Services.AddSingleton<TimeProvider>(time ?? new FakeTimeProvider(StartedAt.AddMinutes(30)));
        });

    private static async Task<(HttpStatusCode Status, JsonElement Body)> GetAsync(TestHost host, string path)
    {
        using var response = await host.Client.GetAsync(new Uri(path, UriKind.Relative)).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        using var document = JsonDocument.Parse(text);
        return (response.StatusCode, document.RootElement.Clone());
    }

    private static async Task<JsonElement> ResultAsync(TestHost host, string path)
    {
        var (status, body) = await GetAsync(host, path).ConfigureAwait(false);
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
        Assert.That(body.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[] { "result" }));
        return body.GetProperty("result");
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.GetString() : null;

    private static JsonElement Summary(JsonElement reports, string name) =>
        reports.EnumerateArray().Single(report => report.GetProperty("name").GetString() == name);

    [Test]
    public async Task TheOverviewCarriesTheRunAndEverySummaryWithoutStderr()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("unreadable")).ConfigureAwait(false);
        var result = await ResultAsync(host, "/api/overview").ConfigureAwait(false);
        var reports = result.GetProperty("reports");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Text(result, "snapshotId"), Is.EqualTo(RunId));
            Assert.That(result.GetProperty("collectedAt").GetDateTimeOffset(), Is.EqualTo(StartedAt));
            Assert.That(Text(result, "atrVersion"), Is.EqualTo("ai-tools-admin 1.42.0"));
            Assert.That(reports.EnumerateArray().Select(r => r.GetProperty("name").GetString()),
                Is.EqualTo(new[] { "layout", "post-upgrade", "assets", "status", "audit" }));
            Assert.That(Text(Summary(reports, "audit"), "verdict"), Is.EqualTo("failed"));
            Assert.That(result.GetRawText(), Does.Not.Contain("stderr").And.Not.Contain("audit trail could not be read"));
            Assert.That(result.GetRawText(), Does.Not.Contain("\"command\":").And.Not.Contain("\"text\":"));
        }
    }

    [Test]
    public async Task TheListCarriesTheSameSummaries()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("findings")).ConfigureAwait(false);
        var overview = await ResultAsync(host, "/api/overview").ConfigureAwait(false);
        var list = await ResultAsync(host, "/api/reports").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(list.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[] { "snapshotId", "items" }));
            Assert.That(list.GetProperty("items").GetRawText(), Is.EqualTo(overview.GetProperty("reports").GetRawText()));
        }
    }

    [Test]
    public async Task WithoutARunEveryReportIsNotCollectedWithoutCounts()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("never-collected")).ConfigureAwait(false);
        var result = await ResultAsync(host, "/api/overview").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[] { "reports" }));
            foreach (var report in result.GetProperty("reports").EnumerateArray())
            {
                Assert.That(Text(report, "verdict"), Is.EqualTo("notCollected"));
                Assert.That(report.TryGetProperty("counts", out _), Is.False, "counts are absent, not zero");
                Assert.That(report.GetProperty("stale").GetBoolean(), Is.False);
            }
        }
    }

    [TestCase(44, false)]
    [TestCase(45, false)]
    [TestCase(46, true)]
    public async Task AReportIsStaleOnceItsRunIsOlderThanStaleAfter(int minutes, bool stale)
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("clean"),
            new FakeTimeProvider(StartedAt.AddMinutes(minutes))).ConfigureAwait(false);
        var result = await ResultAsync(host, "/api/overview").ConfigureAwait(false);
        Assert.That(result.GetProperty("reports").EnumerateArray().Select(r => r.GetProperty("stale").GetBoolean()),
            Is.All.EqualTo(stale));
    }

    [Test]
    public async Task TheDetailCarriesTheCommandStderrAndText()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("unreadable")).ConfigureAwait(false);
        var audit = (await ResultAsync(host, "/api/reports/audit").ConfigureAwait(false)).GetProperty("report");
        var layout = (await ResultAsync(host, "/api/reports/layout").ConfigureAwait(false)).GetProperty("report");
        var status = (await ResultAsync(host, "/api/reports/status").ConfigureAwait(false)).GetProperty("report");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Text(audit, "stderr"), Is.EqualTo("ai-tools audit: the audit trail could not be read\n"));
            Assert.That(Text(audit, "command"), Is.EqualTo("/usr/local/bin/ai-tools audit"));
            Assert.That(Text(audit, "snapshotId"), Is.EqualTo(RunId));
            Assert.That(Text(status, "text"), Does.StartWith("Agent Tools Restricted — host status\n"));
            Assert.That(status.TryGetProperty("counts", out _), Is.False);
            Assert.That(Text(layout, "verdict"), Is.EqualTo("unreadable"));
            Assert.That(layout.GetProperty("counts").GetProperty("unreadable").GetInt32(), Is.EqualTo(1));
            Assert.That(layout.TryGetProperty("text", out _), Is.False, "a records report has no text");
        }
    }

    [TestCase("/api/reports/nope")]
    [TestCase("/api/reports/Layout")]
    [TestCase("/api/reports/nope/records")]
    [TestCase("/api/reports/status/records")]
    [TestCase("/api/reports/audit/records")]
    public async Task AnUnknownReportOrTheRecordsOfATextReportIsNotFound(string path)
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("findings")).ConfigureAwait(false);
        var (status, body) = await GetAsync(host, path).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(Text(body.GetProperty("responseStatus"), "errorCode"), Is.EqualTo("NotFound"));
            Assert.That(body.GetProperty("responseStatus").GetProperty("message").GetString(),
                Does.Not.Contain("nope").And.Not.Contain("Layout"), "the message does not reflect the request");
        }
    }

    [Test]
    public async Task ACursorWalkReadsEveryRecordOnceInStreamOrder()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("findings")).ConfigureAwait(false);
        var all = await ResultAsync(host, "/api/reports/layout/records").ConfigureAwait(false);
        var first = await ResultAsync(host, "/api/reports/layout/records?limit=3").ConfigureAwait(false);
        var cursor = Text(first, "nextCursor")!;
        var second = await ResultAsync(host, "/api/reports/layout/records?limit=3&cursor=" + Uri.EscapeDataString(cursor))
            .ConfigureAwait(false);
        var walked = first.GetProperty("items").EnumerateArray().Concat(second.GetProperty("items").EnumerateArray())
            .Select(record => Text(record, "recordId"));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(all.GetProperty("items").GetArrayLength(), Is.EqualTo(4), "the fixture's layout has 4 rows");
            Assert.That((all.GetProperty("limit").GetInt32(), all.GetProperty("hasMore").GetBoolean()), Is.EqualTo((50, false)));
            Assert.That(all.TryGetProperty("nextCursor", out _), Is.False);
            Assert.That((first.GetProperty("items").GetArrayLength(), first.GetProperty("hasMore").GetBoolean()), Is.EqualTo((3, true)));
            Assert.That((second.GetProperty("items").GetArrayLength(), second.GetProperty("hasMore").GetBoolean()), Is.EqualTo((1, false)));
            Assert.That(second.TryGetProperty("nextCursor", out _), Is.False);
            Assert.That(walked, Is.EqualTo(all.GetProperty("items").EnumerateArray().Select(record => Text(record, "recordId"))));
            Assert.That(Text(second, "snapshotId"), Is.EqualTo(RunId));
            Assert.That(Text(second.GetProperty("report"), "name"), Is.EqualTo("layout"));
            Assert.That(second.GetProperty("report").TryGetProperty("stderr", out _), Is.False);
        }
    }

    [Test]
    public async Task AnExactLastPageHasNoNextCursor()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("findings")).ConfigureAwait(false);
        var page = await ResultAsync(host, "/api/reports/layout/records?limit=4").ConfigureAwait(false);
        Assert.That((page.GetProperty("items").GetArrayLength(), page.GetProperty("hasMore").GetBoolean()), Is.EqualTo((4, false)));
    }

    [Test]
    public async Task TheSeverityFilterHoldsAcrossTheWalkAndMatchesTheCounts()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("findings")).ConfigureAwait(false);
        var first = await ResultAsync(host, "/api/reports/layout/records?severity=attention&limit=1").ConfigureAwait(false);
        var rest = await ResultAsync(host, "/api/reports/layout/records?limit=50&cursor="
            + Uri.EscapeDataString(Text(first, "nextCursor")!)).ConfigureAwait(false);
        var severities = first.GetProperty("items").EnumerateArray().Concat(rest.GetProperty("items").EnumerateArray())
            .Select(record => Text(record, "severity")).ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(severities, Is.All.EqualTo("attention"));
            Assert.That(severities, Has.Count.EqualTo(first.GetProperty("report").GetProperty("counts").GetProperty("attention").GetInt32()));
            Assert.That(severities, Has.Count.GreaterThan(1), "the walk crosses a page");
        }
    }

    [Test]
    public async Task ACursorKeepsReadingItsRunAfterCurrentMoves()
    {
        using var root = new TemporaryRoot();
        const string later = "20261105T121500Z";
        root.CopyRun("findings", RunId);
        root.CopyRun("clean", later);
        root.PointCurrentAt(RunId);
        await using var host = await StartAsync(root.Path).ConfigureAwait(false);
        var first = await ResultAsync(host, "/api/reports/layout/records?limit=1").ConfigureAwait(false);

        root.PointCurrentAt(later);
        var second = await ResultAsync(host, "/api/reports/layout/records?limit=1&cursor="
            + Uri.EscapeDataString(Text(first, "nextCursor")!)).ConfigureAwait(false);
        var fresh = await ResultAsync(host, "/api/reports/layout/records?limit=1").ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Text(second, "snapshotId"), Is.EqualTo(RunId));
            Assert.That(Text(second.GetProperty("report"), "verdict"), Is.EqualTo("attention"));
            Assert.That(Text(fresh, "snapshotId"), Is.EqualTo(later), "control: a first page follows current");
        }
    }

    [Test]
    public async Task AFirstPageReadsTheRunSnapshotNames()
    {
        using var root = new TemporaryRoot();
        const string later = "20261105T121500Z";
        root.CopyRun("findings", RunId);
        root.CopyRun("clean", later);
        root.PointCurrentAt(later);
        await using var host = await StartAsync(root.Path).ConfigureAwait(false);

        var pinned = await ResultAsync(host, "/api/reports/layout/records?limit=1&snapshot=" + RunId).ConfigureAwait(false);
        var next = await ResultAsync(host, "/api/reports/layout/records?limit=1&snapshot=" + RunId + "&cursor="
            + Uri.EscapeDataString(Text(pinned, "nextCursor")!)).ConfigureAwait(false);
        var fresh = await ResultAsync(host, "/api/reports/layout/records?limit=1").ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Text(pinned, "snapshotId"), Is.EqualTo(RunId));
            Assert.That(Text(pinned.GetProperty("report"), "verdict"), Is.EqualTo("attention"));
            Assert.That(Text(next, "snapshotId"), Is.EqualTo(RunId), "the cursor with its own snapshot");
            Assert.That(Text(fresh, "snapshotId"), Is.EqualTo(later), "control: without snapshot, current");
        }
    }

    [Test]
    public async Task ASnapshotThatIsNotKeptIsGone()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("findings")).ConfigureAwait(false);
        var (status, body) = await GetAsync(host, "/api/reports/layout/records?snapshot=20261105T110000Z")
            .ConfigureAwait(false);
        var (control, _) = await GetAsync(host, "/api/reports/layout/records?snapshot=" + RunId).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(control, Is.EqualTo(HttpStatusCode.OK), "control: the run the fixture holds");
            Assert.That(status, Is.EqualTo(HttpStatusCode.Gone));
            Assert.That(Text(body.GetProperty("responseStatus"), "errorCode"), Is.EqualTo("CursorExpired"));
        }
    }

    [Test]
    public async Task ACursorWhoseRunWasPrunedIsGone()
    {
        using var root = new TemporaryRoot();
        const string later = "20261105T121500Z";
        root.CopyRun("findings", RunId);
        root.CopyRun("clean", later);
        root.PointCurrentAt(RunId);
        await using var host = await StartAsync(root.Path).ConfigureAwait(false);
        var first = await ResultAsync(host, "/api/reports/layout/records?limit=1").ConfigureAwait(false);

        root.PointCurrentAt(later);
        root.DeleteRun(RunId);
        var (status, body) = await GetAsync(host, "/api/reports/layout/records?limit=1&cursor="
            + Uri.EscapeDataString(Text(first, "nextCursor")!)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Gone));
            Assert.That(Text(body.GetProperty("responseStatus"), "errorCode"), Is.EqualTo("CursorExpired"));
            Assert.That(body.GetRawText(), Does.Not.Contain(root.Path), "the path stays in the log");
        }
    }

    [TestCase("limit=0", "limit", "OutOfRange")]
    [TestCase("limit=101", "limit", "OutOfRange")]
    [TestCase("limit=abc", "limit", "NotAnInteger")]
    [TestCase("limit=-1", "limit", "NotAnInteger")]
    [TestCase("limit=%2B5", "limit", "NotAnInteger")]
    [TestCase("limit=%205", "limit", "NotAnInteger")]
    [TestCase("limit=1.5", "limit", "NotAnInteger")]
    [TestCase("limit=99999999999", "limit", "NotAnInteger")]
    [TestCase("limit=", "limit", "NotAnInteger")]
    [TestCase("limit=1&limit=2", "limit", "NotAnInteger")]
    [TestCase("severity=bad", "severity", "UnknownValue")]
    [TestCase("severity=Attention", "severity", "UnknownValue")]
    [TestCase("severity=", "severity", "UnknownValue")]
    [TestCase("cursor=garbage", "cursor", "InvalidCursor")]
    [TestCase("cursor=", "cursor", "InvalidCursor")]
    [TestCase("snapshot=latest", "snapshot", "InvalidSnapshot")]
    [TestCase("snapshot=", "snapshot", "InvalidSnapshot")]
    [TestCase("snapshot=..%2F20261105T120000Z", "snapshot", "InvalidSnapshot")]
    [TestCase("snapshot=20261105T120000Z&snapshot=20261105T120000Z", "snapshot", "InvalidSnapshot")]
    public async Task AnInvalidParameterIsA400NamingIt(string query, string field, string errorCode)
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("findings")).ConfigureAwait(false);
        var (status, body) = await GetAsync(host, "/api/reports/layout/records?" + query).ConfigureAwait(false);
        var responseStatus = body.GetProperty("responseStatus");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(Text(responseStatus, "errorCode"), Is.EqualTo("ValidationException"));
            var error = responseStatus.GetProperty("errors").EnumerateArray().Single();
            Assert.That((Text(error, "fieldName"), Text(error, "errorCode")), Is.EqualTo((field, errorCode)));
        }
    }

    [Test]
    public async Task EveryInvalidParameterIsReported()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("findings")).ConfigureAwait(false);
        var (status, body) = await GetAsync(host, "/api/reports/layout/records?limit=0&severity=x&cursor=y")
            .ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body.GetProperty("responseStatus").GetProperty("errors").EnumerateArray()
                .Select(e => Text(e, "fieldName")), Is.EqualTo(new[] { "limit", "severity", "cursor" }));
        }
    }

    [TestCase("/api/reports/post-upgrade/records?cursor={0}", "another report")]
    [TestCase("/api/reports/layout/records?severity=ok&cursor={0}", "another severity")]
    [TestCase("/api/reports/layout/records?severity=attention&snapshot=20261105T121500Z&cursor={0}", "another snapshot")]
    public async Task ACursorUsedOutsideItsWalkIsRejected(string template, string reason)
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("findings")).ConfigureAwait(false);
        var first = await ResultAsync(host, "/api/reports/layout/records?severity=attention&limit=1").ConfigureAwait(false);
        var cursor = Uri.EscapeDataString(Text(first, "nextCursor")!);
        var (status, body) = await GetAsync(host, string.Format(System.Globalization.CultureInfo.InvariantCulture,
            template, cursor)).ConfigureAwait(false);
        var (control, _) = await GetAsync(host, "/api/reports/layout/records?severity=attention&cursor=" + cursor)
            .ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(control, Is.EqualTo(HttpStatusCode.OK), "control: the cursor with its own filter");
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), reason);
            Assert.That(Text(body.GetProperty("responseStatus").GetProperty("errors")[0], "fieldName"), Is.EqualTo("cursor"));
        }
    }

    [Test]
    public async Task AReportWithoutRecordsReturnsAnEmptyPage()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("malformed")).ConfigureAwait(false);
        var page = await ResultAsync(host, "/api/reports/layout/records").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Text(page.GetProperty("report"), "verdict"), Is.EqualTo("malformed"));
            Assert.That((page.GetProperty("items").GetArrayLength(), page.GetProperty("hasMore").GetBoolean()), Is.EqualTo((0, false)));
        }
    }
}
