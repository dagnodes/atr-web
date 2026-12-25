using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace ATR.Web.Tests;

/// <summary>The four <c>/api</c> endpoints over the fixture captures, with the clock fixed 30 minutes after the start of
/// the fixtures' run.</summary>
[TestFixture]
public sealed class EndpointTests
{
    private const string LayoutId = "20261105T120000Z";
    private const string LaterId = "20261105T121500Z";
    private const string AuditId = "20261105T120016Z";
    private static readonly DateTimeOffset RunStart = new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);

    private static Task<TestHost> StartAsync(string root, FakeTimeProvider? time = null) =>
        TestHost.StartAsync("Production", configure: builder =>
        {
            builder.Configuration["Snapshots:Root"] = root;
            builder.Services.AddSingleton<TimeProvider>(time ?? new FakeTimeProvider(RunStart.AddMinutes(30)));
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

    private static string[] Names(JsonElement element) => element.EnumerateObject().Select(p => p.Name).ToArray();

    private static JsonElement Summary(JsonElement reports, string name) =>
        reports.EnumerateArray().Single(report => report.GetProperty("name").GetString() == name);

    private static string? ErrorCode(JsonElement body) => Text(body.GetProperty("responseStatus"), "errorCode");

    [Test]
    public async Task TheOverviewCarriesEachSummaryWithItsOwnCaptureAndNoStderr()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("unreadable")).ConfigureAwait(false);
        var result = await ResultAsync(host, "/api/overview").ConfigureAwait(false);
        var reports = result.GetProperty("reports");
        var audit = Summary(reports, "audit");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Names(result), Is.EqualTo(new[] { "reports" }), "the capture is stated per report");
            Assert.That(reports.EnumerateArray().Select(r => r.GetProperty("name").GetString()),
                Is.EqualTo(new[] { "layout", "post-upgrade", "assets", "status", "audit" }));
            Assert.That(reports.EnumerateArray().Select(r => Text(r, "snapshotId")),
                Is.EqualTo(new[] { LayoutId, "20261105T120010Z", "20261105T120011Z", "20261105T120012Z", AuditId }));
            Assert.That((Text(audit, "snapshotId"), audit.GetProperty("collectedAt").GetDateTimeOffset(), Text(audit, "atrVersion")),
                Is.EqualTo(((string?)AuditId, RunStart.AddSeconds(16), (string?)"ai-tools-admin 1.42.0")));
            Assert.That(Names(audit), Is.EqualTo(new[]
            {
                "name", "kind", "snapshotId", "collectedAt", "atrVersion", "exitCode", "verdict", "stale",
            }));
            Assert.That(Text(audit, "verdict"), Is.EqualTo("Failed"));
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
            Assert.That(Names(list), Is.EqualTo(new[] { "items" }));
            Assert.That(list.GetProperty("items").GetRawText(), Is.EqualTo(overview.GetProperty("reports").GetRawText()));
        }
    }

    [Test]
    public async Task EachSummaryStatesItsOwnTimeVersionAndStaleness()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("mixed")).ConfigureAwait(false);
        var reports = (await ResultAsync(host, "/api/overview").ConfigureAwait(false)).GetProperty("reports");
        var postUpgrade = Summary(reports, "post-upgrade");
        var status = Summary(reports, "status");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Text(Summary(reports, "layout"), "atrVersion"), Is.EqualTo("ai-tools-admin 1.42.0"));
            Assert.That((Text(postUpgrade, "atrVersion"), postUpgrade.GetProperty("stale").GetBoolean()),
                Is.EqualTo(((string?)"ai-tools-admin 1.41.0", true)), "two hours old at 12:30");
            Assert.That(Summary(reports, "layout").GetProperty("stale").GetBoolean(), Is.False);
            Assert.That(Summary(reports, "assets").TryGetProperty("atrVersion", out _), Is.False, "no version line");
            Assert.That(Names(status), Is.EqualTo(new[] { "name", "kind", "verdict", "stale" }),
                "a report never collected has no capture, time, version, exit or counts of another report");
            Assert.That((Text(status, "verdict"), status.GetProperty("stale").GetBoolean()), Is.EqualTo(("NotCollected", false)));
            Assert.That(Summary(reports, "audit").GetProperty("collectedAt").GetDateTimeOffset(),
                Is.EqualTo(RunStart.AddMinutes(15).AddSeconds(16)));
        }
    }

    [Test]
    public async Task WithoutACaptureEveryReportIsNotCollectedWithoutCounts()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("never-collected")).ConfigureAwait(false);
        var result = await ResultAsync(host, "/api/overview").ConfigureAwait(false);
        Assert.That(result.GetProperty("reports").EnumerateArray().Select(report =>
                (Text(report, "verdict"), string.Join(',', Names(report)))),
            Is.All.EqualTo(((string?)"NotCollected", "name,kind,verdict,stale")));
    }

    // The clock is 44, 45 or 46 minutes after audit's capture started, which is 16 seconds after layout's.
    [TestCase(44, false, false)]
    [TestCase(45, false, true)]
    [TestCase(46, true, true)]
    public async Task AReportIsStaleOnceItsOwnCaptureIsOlderThanStaleAfter(int minutes, bool auditStale, bool layoutStale)
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("clean"),
            new FakeTimeProvider(RunStart.AddSeconds(16).AddMinutes(minutes))).ConfigureAwait(false);
        var reports = (await ResultAsync(host, "/api/overview").ConfigureAwait(false)).GetProperty("reports");
        Assert.That((Summary(reports, "audit").GetProperty("stale").GetBoolean(),
                Summary(reports, "layout").GetProperty("stale").GetBoolean()),
            Is.EqualTo((auditStale, layoutStale)), "exactly StaleAfter is not stale");
    }

    [Test]
    public async Task TheDetailCarriesTheCommandStderrAndTextOfItsCapture()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("unreadable")).ConfigureAwait(false);
        var audit = (await ResultAsync(host, "/api/reports/audit").ConfigureAwait(false)).GetProperty("report");
        var layout = (await ResultAsync(host, "/api/reports/layout").ConfigureAwait(false)).GetProperty("report");
        var status = (await ResultAsync(host, "/api/reports/status").ConfigureAwait(false)).GetProperty("report");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Text(audit, "stderr"), Is.EqualTo("ai-tools audit: the audit trail could not be read\n"));
            Assert.That(Text(audit, "command"), Is.EqualTo("/usr/local/bin/ai-tools audit"));
            Assert.That((Text(audit, "snapshotId"), Text(audit, "atrVersion")),
                Is.EqualTo(((string?)AuditId, (string?)"ai-tools-admin 1.42.0")));
            Assert.That(Text(layout, "snapshotId"), Is.EqualTo(LayoutId), "each report its own capture");
            Assert.That(Text(status, "text"), Does.StartWith("Agent Tools Restricted — host status\n"));
            Assert.That(status.TryGetProperty("counts", out _), Is.False);
            Assert.That(Text(layout, "verdict"), Is.EqualTo("Unreadable"));
            Assert.That(layout.GetProperty("counts").GetProperty("unreadable").GetInt32(), Is.EqualTo(1));
            Assert.That(layout.TryGetProperty("text", out _), Is.False, "a records report has no text");
        }
    }

    /// <summary>A capture whose standard output is a byte past the bound the collector saves a stream under is
    /// a 200 that says so: malformed with its code, in the detail, the page and the overview, and without the
    /// text.</summary>
    [Test]
    public async Task AReportWhoseStreamIsPastTheBoundIsMalformedWithItsCode()
    {
        using var root = new TemporaryRoot();
        foreach (var report in new[] { "layout", "post-upgrade", "assets", "status", "audit" })
        {
            var id = TemporaryRoot.GetFixtureSnapshotId("clean", report);
            root.CopyCapture("clean", report, id);
            root.Publish(report, id);
            if (report is "status" or "layout")
            {
                await File.WriteAllBytesAsync(Path.Combine(root.GetCapturePath(report, id), report + ".stdout"),
                    new byte[ServiceInterface.Records.SnapshotReader.MaxStreamBytes + 1]).ConfigureAwait(false);
            }
        }

        await using var host = await StartAsync(root.Path).ConfigureAwait(false);
        var status = (await ResultAsync(host, "/api/reports/status").ConfigureAwait(false)).GetProperty("report");
        var page = await ResultAsync(host, "/api/reports/layout/records").ConfigureAwait(false);
        var reports = (await ResultAsync(host, "/api/overview").ConfigureAwait(false)).GetProperty("reports");
        using (Assert.EnterMultipleScope())
        {
            Assert.That((Text(status, "verdict"), Text(status, "snapshotErrorCode"), status.GetProperty("exitCode").GetInt32()),
                Is.EqualTo(((string?)"Malformed", (string?)"stream-too-large", 0)));
            Assert.That(status.TryGetProperty("text", out _), Is.False);
            Assert.That((Text(page.GetProperty("report"), "verdict"), Text(page.GetProperty("report"), "snapshotErrorCode"),
                    page.GetProperty("items").GetArrayLength()),
                Is.EqualTo(((string?)"Malformed", (string?)"stream-too-large", 0)));
            Assert.That(page.GetProperty("report").TryGetProperty("counts", out _), Is.False);
            Assert.That(Text(Summary(reports, "layout"), "snapshotErrorCode"), Is.EqualTo("stream-too-large"));
            Assert.That(Text(Summary(reports, "assets"), "verdict"), Is.EqualTo("Clean"), "the other reports are read");
        }
    }

    [Test]
    public async Task AReportThatTimedOutIsFailedWithItsCode()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("timed-out")).ConfigureAwait(false);
        var layout = (await ResultAsync(host, "/api/reports/layout").ConfigureAwait(false)).GetProperty("report");
        var status = (await ResultAsync(host, "/api/reports/status").ConfigureAwait(false)).GetProperty("report");
        var page = await ResultAsync(host, "/api/reports/layout/records").ConfigureAwait(false);
        var reports = (await ResultAsync(host, "/api/overview").ConfigureAwait(false)).GetProperty("reports");
        using (Assert.EnterMultipleScope())
        {
            Assert.That((Text(layout, "verdict"), Text(layout, "snapshotErrorCode"), layout.GetProperty("exitCode").GetInt32()),
                Is.EqualTo(((string?)"Failed", (string?)"timed-out", 137)));
            Assert.That(layout.TryGetProperty("counts", out _), Is.False);
            Assert.That((Text(status, "snapshotErrorCode"), Text(status, "text")),
                Is.EqualTo(((string?)"timed-out", (string?)"Agent Tools Restricted — host status\n")));
            Assert.That((page.GetProperty("items").GetArrayLength(), page.GetProperty("hasMore").GetBoolean()), Is.EqualTo((0, false)));
            Assert.That(Text(Summary(reports, "status"), "snapshotErrorCode"), Is.EqualTo("timed-out"));
            Assert.That(Text(Summary(reports, "post-upgrade"), "verdict"), Is.EqualTo("Clean"));
        }
    }

    [Test]
    public async Task AReportIsReadAloneAndOneThatCannotBeReadFailsTheLists()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("vanished")).ConfigureAwait(false);
        var status = (await ResultAsync(host, "/api/reports/status").ConfigureAwait(false)).GetProperty("report");
        var assets = await ResultAsync(host, "/api/reports/assets/records").ConfigureAwait(false);
        var (layout, layoutBody) = await GetAsync(host, "/api/reports/layout").ConfigureAwait(false);
        var (overview, _) = await GetAsync(host, "/api/overview").ConfigureAwait(false);
        var (list, _) = await GetAsync(host, "/api/reports").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Text(status, "verdict"), Is.EqualTo("Clean"), "status beside a layout whose capture is gone");
            Assert.That(Text(assets.GetProperty("report"), "verdict"), Is.EqualTo("NotCollected"));
            Assert.That((layout, ErrorCode(layoutBody)), Is.EqualTo((HttpStatusCode.ServiceUnavailable, (string?)"SnapshotUnavailable")));
            Assert.That((overview, list), Is.EqualTo((HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable)));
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
            Assert.That(ErrorCode(body), Is.EqualTo("NotFound"));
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
            Assert.That(Names(all), Is.EqualTo(new[] { "report", "items", "limit", "hasMore" }));
            Assert.That((first.GetProperty("items").GetArrayLength(), first.GetProperty("hasMore").GetBoolean()), Is.EqualTo((3, true)));
            Assert.That((second.GetProperty("items").GetArrayLength(), second.GetProperty("hasMore").GetBoolean()), Is.EqualTo((1, false)));
            Assert.That(second.TryGetProperty("nextCursor", out _), Is.False);
            Assert.That(walked, Is.EqualTo(all.GetProperty("items").EnumerateArray().Select(record => Text(record, "recordId"))));
            Assert.That(Text(second.GetProperty("report"), "snapshotId"), Is.EqualTo(LayoutId));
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

    /// <summary>The walk the client makes over the <c>paged</c> fixture: pages of 50 pinned to the report's capture, and
    /// a page read again with its cursor, as "previous" does.</summary>
    [Test]
    public async Task AWalkOfTheClientsPagesReadsTheHundredAndOneRecordsOfPagedInThreePages()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("paged")).ConfigureAwait(false);
        var first = "/api/reports/layout/records?limit=50&snapshot=" + LayoutId;
        var pages = new List<JsonElement> { await ResultAsync(host, first).ConfigureAwait(false) };
        var cursors = new List<string>();
        while (Text(pages[^1], "nextCursor") is { } cursor)
        {
            cursors.Add(cursor);
            pages.Add(await ResultAsync(host, first + "&cursor=" + Uri.EscapeDataString(cursor)).ConfigureAwait(false));
        }
        var again = await ResultAsync(host, first + "&cursor=" + Uri.EscapeDataString(cursors[0])).ConfigureAwait(false);
        static string?[] Ids(JsonElement page) =>
            page.GetProperty("items").EnumerateArray().Select(record => Text(record, "recordId")).ToArray();
        var counts = pages[0].GetProperty("report").GetProperty("counts");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(pages.Select(page => page.GetProperty("items").GetArrayLength()), Is.EqualTo(new[] { 50, 50, 1 }));
            Assert.That(pages.Select(page => page.GetProperty("hasMore").GetBoolean()), Is.EqualTo(new[] { true, true, false }));
            Assert.That(pages.SelectMany(Ids).Distinct().Count(), Is.EqualTo(101), "every record has an identity of its own");
            Assert.That(Ids(again), Is.EqualTo(Ids(pages[1])));
            Assert.That((counts.GetProperty("attention").GetInt32(), counts.GetProperty("ok").GetInt32()), Is.EqualTo((34, 67)));
            Assert.That(Text(pages[0].GetProperty("report"), "verdict"), Is.EqualTo("Attention"));
        }
    }

    [Test]
    public async Task TheSeverityFilterHoldsAcrossTheWalkAndMatchesTheCounts()
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("findings")).ConfigureAwait(false);
        var first = await ResultAsync(host, "/api/reports/layout/records?severity=Attention&limit=1").ConfigureAwait(false);
        var rest = await ResultAsync(host, "/api/reports/layout/records?limit=50&cursor="
            + Uri.EscapeDataString(Text(first, "nextCursor")!)).ConfigureAwait(false);
        var severities = first.GetProperty("items").EnumerateArray().Concat(rest.GetProperty("items").EnumerateArray())
            .Select(record => Text(record, "severity")).ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(severities, Is.All.EqualTo("Attention"));
            Assert.That(severities, Has.Count.EqualTo(first.GetProperty("report").GetProperty("counts").GetProperty("attention").GetInt32()));
            Assert.That(severities, Has.Count.GreaterThan(1), "the walk crosses a page");
        }
    }

    [Test]
    public async Task ACursorKeepsReadingItsCaptureAfterCurrentMoves()
    {
        using var root = new TemporaryRoot();
        root.CopyCapture("findings", "layout", LayoutId);
        root.CopyCapture("clean", "layout", LaterId);
        root.Publish("layout", LayoutId);
        await using var host = await StartAsync(root.Path).ConfigureAwait(false);
        var first = await ResultAsync(host, "/api/reports/layout/records?limit=1").ConfigureAwait(false);

        root.Publish("layout", LaterId);
        var second = await ResultAsync(host, "/api/reports/layout/records?limit=1&cursor="
            + Uri.EscapeDataString(Text(first, "nextCursor")!)).ConfigureAwait(false);
        var fresh = await ResultAsync(host, "/api/reports/layout/records?limit=1").ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Text(second.GetProperty("report"), "snapshotId"), Is.EqualTo(LayoutId));
            Assert.That(Text(second.GetProperty("report"), "verdict"), Is.EqualTo("Attention"));
            Assert.That(Text(fresh.GetProperty("report"), "snapshotId"), Is.EqualTo(LaterId), "control: a first page follows current");
        }
    }

    [Test]
    public async Task AFirstPageReadsTheCaptureSnapshotNames()
    {
        using var root = new TemporaryRoot();
        root.CopyCapture("findings", "layout", LayoutId);
        root.CopyCapture("clean", "layout", LaterId);
        root.Publish("layout", LaterId);
        await using var host = await StartAsync(root.Path).ConfigureAwait(false);

        var pinned = await ResultAsync(host, "/api/reports/layout/records?limit=1&snapshot=" + LayoutId).ConfigureAwait(false);
        var next = await ResultAsync(host, "/api/reports/layout/records?limit=1&snapshot=" + LayoutId + "&cursor="
            + Uri.EscapeDataString(Text(pinned, "nextCursor")!)).ConfigureAwait(false);
        var fresh = await ResultAsync(host, "/api/reports/layout/records?limit=1").ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Text(pinned.GetProperty("report"), "snapshotId"), Is.EqualTo(LayoutId));
            Assert.That(Text(pinned.GetProperty("report"), "verdict"), Is.EqualTo("Attention"));
            Assert.That(Text(next.GetProperty("report"), "snapshotId"), Is.EqualTo(LayoutId), "the cursor with its own snapshot");
            Assert.That(Text(fresh.GetProperty("report"), "snapshotId"), Is.EqualTo(LaterId), "control: without snapshot, current");
        }
    }

    [TestCase("20261105T110000Z", "an id no capture has")]
    [TestCase("20261105T120010Z", "the id of post-upgrade's capture")]
    public async Task ASnapshotTheReportDoesNotHoldIsGone(string snapshot, string reason)
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("findings")).ConfigureAwait(false);
        var (status, body) = await GetAsync(host, "/api/reports/layout/records?snapshot=" + snapshot).ConfigureAwait(false);
        var (control, _) = await GetAsync(host, "/api/reports/layout/records?snapshot=" + LayoutId).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(control, Is.EqualTo(HttpStatusCode.OK), "control: the capture the fixture publishes");
            Assert.That((status, ErrorCode(body)), Is.EqualTo((HttpStatusCode.Gone, (string?)"CursorExpired")), reason);
        }
    }

    [Test]
    public async Task ACaptureNewerThanCurrentWasNotPublishedAndIsGone()
    {
        using var root = new TemporaryRoot();
        root.CopyCapture("findings", "layout", LayoutId);
        root.Publish("layout", LayoutId);
        // Renamed into place by a run that stopped before its swap.
        root.CopyCapture("clean", "layout", LaterId);
        await using var host = await StartAsync(root.Path).ConfigureAwait(false);

        var (status, body) = await GetAsync(host, "/api/reports/layout/records?snapshot=" + LaterId).ConfigureAwait(false);
        var detail = (await ResultAsync(host, "/api/reports/layout").ConfigureAwait(false)).GetProperty("report");

        using (Assert.EnterMultipleScope())
        {
            Assert.That((status, ErrorCode(body)), Is.EqualTo((HttpStatusCode.Gone, (string?)"CursorExpired")));
            Assert.That(Text(detail, "snapshotId"), Is.EqualTo(LayoutId));
        }
    }

    [Test]
    public async Task OneIdInTwoReportsNamesTwoCaptures()
    {
        using var root = new TemporaryRoot();
        root.CopyCapture("findings", "layout", LayoutId);
        root.Publish("layout", LayoutId);
        root.CopyCapture("findings", "post-upgrade", LayoutId);
        root.Publish("post-upgrade", LayoutId);
        await using var host = await StartAsync(root.Path).ConfigureAwait(false);

        var layout = await ResultAsync(host, "/api/reports/layout/records?limit=1&snapshot=" + LayoutId).ConfigureAwait(false);
        var postUpgrade = await ResultAsync(host, "/api/reports/post-upgrade/records?limit=1&snapshot=" + LayoutId)
            .ConfigureAwait(false);
        var (foreign, body) = await GetAsync(host, "/api/reports/post-upgrade/records?cursor="
            + Uri.EscapeDataString(Text(layout, "nextCursor")!)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(layout.GetProperty("report").GetProperty("counts").GetProperty("attention").GetInt32(), Is.EqualTo(3));
            Assert.That(postUpgrade.GetProperty("report").GetProperty("counts").GetProperty("attention").GetInt32(), Is.EqualTo(1));
            Assert.That((foreign, Text(body.GetProperty("responseStatus").GetProperty("errors")[0], "fieldName")),
                Is.EqualTo((HttpStatusCode.BadRequest, (string?)"Cursor")), "a cursor of the same id in another report");
        }
    }

    [Test]
    public async Task ACursorWhoseCaptureWasPrunedIsGone()
    {
        using var root = new TemporaryRoot();
        root.CopyCapture("findings", "layout", LayoutId);
        root.CopyCapture("clean", "layout", LaterId);
        root.Publish("layout", LayoutId);
        await using var host = await StartAsync(root.Path).ConfigureAwait(false);
        var first = await ResultAsync(host, "/api/reports/layout/records?limit=1").ConfigureAwait(false);

        root.Publish("layout", LaterId);
        root.Prune("layout", LayoutId);
        var (status, body) = await GetAsync(host, "/api/reports/layout/records?limit=1&cursor="
            + Uri.EscapeDataString(Text(first, "nextCursor")!)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That((status, ErrorCode(body)), Is.EqualTo((HttpStatusCode.Gone, (string?)"CursorExpired")));
            Assert.That(body.GetRawText(), Does.Not.Contain(root.Path), "the path stays in the log");
        }
    }

    [TestCase("limit=0", "Limit", "InclusiveBetween")]
    [TestCase("limit=101", "Limit", "InclusiveBetween")]
    [TestCase("limit=abc", "Limit", "NotAnInteger")]
    [TestCase("limit=-1", "Limit", "NotAnInteger")]
    [TestCase("limit=%2B5", "Limit", "NotAnInteger")]
    [TestCase("limit=%205", "Limit", "NotAnInteger")]
    [TestCase("limit=1.5", "Limit", "NotAnInteger")]
    [TestCase("limit=99999999999", "Limit", "NotAnInteger")]
    [TestCase("limit=", "Limit", "NotAnInteger")]
    [TestCase("limit=1&limit=2", "Limit", "NotAnInteger")]
    [TestCase("severity=bad", "Severity", "Enum")]
    [TestCase("severity=Attention,Ok", "Severity", "Enum")]
    [TestCase("severity=", "Severity", "Enum")]
    [TestCase("cursor=garbage", "Cursor", "InvalidCursor")]
    [TestCase("cursor=", "Cursor", "InvalidCursor")]
    [TestCase("snapshot=latest", "Snapshot", "RegularExpression")]
    [TestCase("snapshot=", "Snapshot", "RegularExpression")]
    [TestCase("snapshot=current", "Snapshot", "RegularExpression")]
    [TestCase("snapshot=.partial-20261105T120000Z", "Snapshot", "RegularExpression")]
    [TestCase("snapshot=..%2F20261105T120000Z", "Snapshot", "RegularExpression")]
    [TestCase("snapshot=20261105T120000Z%0A", "Snapshot", "RegularExpression")]
    [TestCase("snapshot=20261105T120000Z&snapshot=20261105T120000Z", "Snapshot", "RegularExpression")]
    public async Task AnInvalidParameterIsA400NamingIt(string query, string field, string errorCode)
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("findings")).ConfigureAwait(false);
        var (status, body) = await GetAsync(host, "/api/reports/layout/records?" + query).ConfigureAwait(false);
        var responseStatus = body.GetProperty("responseStatus");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            var error = responseStatus.GetProperty("errors").EnumerateArray().Single();
            Assert.That((Text(responseStatus, "errorCode"), Text(responseStatus, "message")),
                Is.EqualTo((Text(error, "errorCode"), Text(error, "message"))), "the status repeats the field's error");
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
                .Select(e => Text(e, "fieldName")), Is.EqualTo(new[] { "Limit", "Severity", "Cursor" }));
            Assert.That(Text(body.GetProperty("responseStatus"), "errorCode"), Is.EqualTo("InclusiveBetween"),
                "the code of the first field");
        }
    }

    [TestCase("/api/reports/post-upgrade/records?cursor={0}", "another report")]
    [TestCase("/api/reports/layout/records?severity=Ok&cursor={0}", "another severity")]
    [TestCase("/api/reports/layout/records?severity=Attention&snapshot=20261105T121500Z&cursor={0}", "another snapshot")]
    public async Task ACursorUsedOutsideItsWalkIsRejected(string template, string reason)
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture("findings")).ConfigureAwait(false);
        var first = await ResultAsync(host, "/api/reports/layout/records?severity=Attention&limit=1").ConfigureAwait(false);
        var cursor = Uri.EscapeDataString(Text(first, "nextCursor")!);
        var (status, body) = await GetAsync(host, string.Format(System.Globalization.CultureInfo.InvariantCulture,
            template, cursor)).ConfigureAwait(false);
        var (control, _) = await GetAsync(host, "/api/reports/layout/records?severity=Attention&cursor=" + cursor)
            .ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(control, Is.EqualTo(HttpStatusCode.OK), "control: the cursor with its own filter");
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), reason);
            Assert.That(Text(body.GetProperty("responseStatus").GetProperty("errors")[0], "fieldName"), Is.EqualTo("Cursor"));
        }
    }

    [TestCase("malformed", "Malformed")]
    [TestCase("never-collected", "NotCollected")]
    public async Task AReportWithoutRecordsReturnsAnEmptyPage(string fixture, string verdict)
    {
        await using var host = await StartAsync(RepositoryPaths.Fixture(fixture)).ConfigureAwait(false);
        var page = await ResultAsync(host, "/api/reports/layout/records").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Text(page.GetProperty("report"), "verdict"), Is.EqualTo(verdict));
            Assert.That((page.GetProperty("items").GetArrayLength(), page.GetProperty("hasMore").GetBoolean()), Is.EqualTo((0, false)));
            Assert.That(page.TryGetProperty("nextCursor", out _), Is.False);
        }
    }
}
