using ATR.WebUI.ServiceInterface.Errors;
using ATR.WebUI.ServiceInterface.Records;
using ATR.WebUI.ServiceModel.Types;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ATR.WebUI.Tests;

/// <summary>The reader over the run directories tests/fixtures/snapshots/generate.sh writes.</summary>
[TestFixture]
public sealed class SnapshotReaderTests
{
    private const string RunId = "20261105T120000Z";
    private static readonly DateTimeOffset StartedAt = new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);

    private static SnapshotReader Reader(string root, Action<int>? afterResolve = null) =>
        new(Options.Create(new SnapshotsOptions { Root = root }), NullLogger<SnapshotReader>.Instance)
        {
            AfterResolve = afterResolve,
        };

    private static Task<Snapshot> ReadFixtureAsync(string name) => Reader(RepositoryPaths.Fixture(name)).ReadAsync(default);

    private static ReportReading Report(Snapshot snapshot, string name) => snapshot.Reports.Single(r => r.Report.Name == name);

    private static (AtrVerdict, string?, int?) Outcome(Snapshot snapshot, string name)
    {
        var reading = Report(snapshot, name);
        return (reading.Outcome.Verdict, reading.Outcome.ErrorCode, reading.ExitCode);
    }

    [Test]
    public async Task ACleanRunReadsEveryReportWithTheRunMetadata()
    {
        var snapshot = await ReadFixtureAsync("clean").ConfigureAwait(false);
        var layout = Report(snapshot, "layout");
        var status = Report(snapshot, "status");
        using (Assert.EnterMultipleScope())
        {
            Assert.That((snapshot.SnapshotId, snapshot.CollectedAt, snapshot.AtrVersion),
                Is.EqualTo((RunId, (DateTimeOffset?)StartedAt, "ai-tools-admin 1.42.0")));
            Assert.That(snapshot.Reports.Select(r => r.Report), Is.EqualTo(ReportNames.All));
            Assert.That(snapshot.Reports.Select(r => r.Outcome.Verdict), Is.All.EqualTo(AtrVerdict.Clean));
            Assert.That(snapshot.Reports.Select(r => r.CollectedAt), Is.All.EqualTo(StartedAt));
            Assert.That(layout.Records, Has.Count.EqualTo(2));
            Assert.That(layout.Outcome.Counts!.Ok, Is.EqualTo(2));
            Assert.That(layout.Command, Is.EqualTo(
                "/usr/local/libexec/ai-tools/ai-tools-admin system layout --check --all --format tsv"));
            Assert.That(layout.Stderr, Is.Null, "an empty standard error reads as none");
            Assert.That(Report(snapshot, "assets").Outcome.Counts!.Ok, Is.Zero, "a 0-byte stream is the clean result");
            Assert.That(status.Text, Does.StartWith("Agent Tools Restricted — host status\n"));
            Assert.That((status.Records, status.Outcome.Counts), Is.EqualTo(((IReadOnlyList<AtrRecordInfo>?)null, (AtrSeverityCounts?)null)));
        }
    }

    [Test]
    public async Task FindingsCarryTheirCountsAndRawBytes()
    {
        var snapshot = await ReadFixtureAsync("findings").ConfigureAwait(false);
        var layout = Report(snapshot, "layout");
        var advisory = layout.Records!.Single(r => r.SeverityRaw is not null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Outcome(snapshot, "layout"), Is.EqualTo((AtrVerdict.Attention, (string?)null, (int?)4)));
            Assert.That((layout.Outcome.Counts!.Attention, layout.Outcome.Counts.Ok), Is.EqualTo((3, 1)),
                "the unknown severity counts as attention");
            Assert.That((advisory.Severity, advisory.SeverityRaw), Is.EqualTo((AtrSeverity.Attention, "advisory")));
            Assert.That(advisory.Operator!.RawBase64, Is.Not.Null);
            Assert.That(advisory.Subject.Text, Is.EqualTo("/srv/a\tb"));
            Assert.That(layout.Records![1].Subject.RawBase64, Is.Not.Null);
            Assert.That(Report(snapshot, "post-upgrade").Records![0].Item.Select(c => c.Text),
                Is.EqualTo(new[] { "hooks", "PostToolUse" }));
            Assert.That(Outcome(snapshot, "status"), Is.EqualTo((AtrVerdict.Attention, (string?)null, (int?)4)));
        }
    }

    [Test]
    public async Task AnUnreadableRunKeepsItsVerdictsAndStandardError()
    {
        var snapshot = await ReadFixtureAsync("unreadable").ConfigureAwait(false);
        var postUpgrade = Report(snapshot, "post-upgrade");
        var audit = Report(snapshot, "audit");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Outcome(snapshot, "layout"), Is.EqualTo((AtrVerdict.Unreadable, (string?)null, (int?)5)));
            Assert.That(postUpgrade.Outcome.Verdict, Is.EqualTo(AtrVerdict.Unreadable), "exit 5 without a row");
            Assert.That(postUpgrade.Outcome.Counts!.Unreadable, Is.Zero);
            Assert.That(Outcome(snapshot, "assets"), Is.EqualTo((AtrVerdict.Unreadable, (string?)null, (int?)5)));
            Assert.That((audit.Outcome.Verdict, audit.ExitCode, audit.Outcome.Counts),
                Is.EqualTo((AtrVerdict.Failed, (int?)1, (AtrSeverityCounts?)null)));
            Assert.That(audit.Stderr, Is.EqualTo("ai-tools audit: the audit trail could not be read\n"));
        }
    }

    [Test]
    public async Task EachBrokenFileIsAMalformedReportAndTheRestAreRead()
    {
        var snapshot = await ReadFixtureAsync("malformed").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Outcome(snapshot, "layout"),
                Is.EqualTo((AtrVerdict.Malformed, ReportErrorCodes.StreamMalformed, (int?)0)), "a CR in the header");
            Assert.That(Outcome(snapshot, "post-upgrade"),
                Is.EqualTo((AtrVerdict.Malformed, ReportErrorCodes.ExitUnreadable, (int?)null)), "an exit file of 'four'");
            Assert.That(Outcome(snapshot, "assets"),
                Is.EqualTo((AtrVerdict.Malformed, ReportErrorCodes.StreamMalformed, (int?)0)), "no standard output file");
            Assert.That(Outcome(snapshot, "status"), Is.EqualTo((AtrVerdict.Clean, (string?)null, (int?)0)));
            Assert.That(Outcome(snapshot, "audit"), Is.EqualTo((AtrVerdict.NotCollected, (string?)null, (int?)null)),
                "a report without any file");
            Assert.That(snapshot.Reports.Where(r => r.Outcome.Verdict == AtrVerdict.Malformed).Select(r => r.Outcome.Counts),
                Is.All.Null);
        }
    }

    [Test]
    public async Task ARowStreamThatDisagreesWithItsExitIsMalformed()
    {
        var snapshot = await ReadFixtureAsync("exit-mismatch").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Outcome(snapshot, "layout"),
                Is.EqualTo((AtrVerdict.Malformed, ReportErrorCodes.ExitFoldMismatch, (int?)0)));
            Assert.That(Outcome(snapshot, "post-upgrade"),
                Is.EqualTo((AtrVerdict.Malformed, ReportErrorCodes.ExitFoldMismatch, (int?)4)));
            Assert.That(Outcome(snapshot, "assets"), Is.EqualTo((AtrVerdict.Attention, (string?)null, (int?)4)),
                "exit 4 without a row");
            Assert.That(Report(snapshot, "layout").Records, Is.Null);
        }
    }

    [Test]
    public async Task AHeaderOnlyStreamIsAReadingWithoutRows()
    {
        var snapshot = await ReadFixtureAsync("header-only").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Outcome(snapshot, "layout"), Is.EqualTo((AtrVerdict.Clean, (string?)null, (int?)0)));
            Assert.That(Outcome(snapshot, "post-upgrade"), Is.EqualTo((AtrVerdict.Attention, (string?)null, (int?)4)));
            Assert.That(Report(snapshot, "layout").Records, Is.Empty);
            Assert.That(Report(snapshot, "layout").Outcome.Counts, Is.Not.Null);
        }
    }

    [Test]
    public async Task ARunWithoutMetaMakesEveryReportMalformed()
    {
        var snapshot = await ReadFixtureAsync("meta-missing").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That((snapshot.SnapshotId, snapshot.CollectedAt), Is.EqualTo((RunId, (DateTimeOffset?)null)));
            Assert.That(snapshot.Reports.Select(r => (r.Outcome.Verdict, r.Outcome.ErrorCode)),
                Is.All.EqualTo((AtrVerdict.Malformed, ReportErrorCodes.MetaMissing)));
        }
    }

    [Test]
    public async Task WithoutCurrentEveryReportIsNotCollected()
    {
        var snapshot = await ReadFixtureAsync("never-collected").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Directory.Exists(Path.Combine(RepositoryPaths.Fixture("never-collected"), "runs", RunId)),
                Is.True, "the fixture holds an incomplete run");
            Assert.That((snapshot.SnapshotId, snapshot.CollectedAt, snapshot.AtrVersion),
                Is.EqualTo(((string?)null, (DateTimeOffset?)null, (string?)null)));
            Assert.That(snapshot.Reports.Select(r => r.Outcome), Is.All.EqualTo(Verdicts.NotCollected));
        }
    }

    [Test]
    public async Task ACurrentLinkToAVanishedRunIsUnavailableAfterTheSecondResolve()
    {
        var attempts = new List<int>();
        var reader = Reader(RepositoryPaths.Fixture("vanished"), attempts.Add);
        Assert.That(File.ResolveLinkTarget(Path.Combine(RepositoryPaths.Fixture("vanished"), "current"), false),
            Is.Not.Null, "the fixture's current is a link");

        var thrown = await Assert.ThrowsAsync<SnapshotUnavailableException>(() => reader.ReadAsync(default))
            .ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(attempts, Is.EqualTo(new[] { 1, 2 }));
            Assert.That(thrown!.InnerException, Is.InstanceOf<IOException>());
            Assert.That(thrown.StatusCode, Is.EqualTo(503));
        }
    }

    [Test]
    public async Task ARunPrunedAfterTheFirstResolveIsReadFromTheRunCurrentNowNames()
    {
        using var root = new TemporaryRoot();
        const string replacement = "20261105T121500Z";
        root.CopyRun("clean", RunId);
        root.CopyRun("findings", replacement);
        root.PointCurrentAt(RunId);
        var reader = Reader(root.Path, attempt =>
        {
            if (attempt == 1)
            {
                // The collector's swap and prune, between the reader's resolve and its read.
                root.PointCurrentAt(replacement);
                Directory.Delete(System.IO.Path.Combine(root.Path, "runs", RunId), recursive: true);
            }
        });

        var snapshot = await reader.ReadAsync(default).ConfigureAwait(false);

        Assert.That((snapshot.SnapshotId, Outcome(snapshot, "layout").Item1), Is.EqualTo((replacement, AtrVerdict.Attention)));
    }

    [Test]
    public async Task AMissingRootIsUnavailable()
    {
        using var root = new TemporaryRoot();
        await Assert.ThrowsAsync<SnapshotUnavailableException>(() =>
            Reader(System.IO.Path.Combine(root.Path, "absent")).ReadAsync(default)).ConfigureAwait(false);
    }

    [TestCase("../clean/runs/20261105T120000Z")]
    [TestCase("/etc")]
    [TestCase("runs/latest")]
    [TestCase("runs/20261105T120000Z/")]
    public async Task ACurrentLinkOutsideRunsIsUnavailableWithoutAnotherAttempt(string target)
    {
        using var root = new TemporaryRoot();
        root.CopyRun("clean", RunId);
        File.CreateSymbolicLink(System.IO.Path.Combine(root.Path, "current"), target);
        var attempts = new List<int>();

        await Assert.ThrowsAsync<SnapshotUnavailableException>(() => Reader(root.Path, attempts.Add).ReadAsync(default))
            .ConfigureAwait(false);
        Assert.That(attempts, Is.Empty);
    }

    [TestCase("layout.stdout")]
    [TestCase("meta")]
    public async Task AFileInARunThatIsASymbolicLinkIsUnavailable(string name)
    {
        using var root = new TemporaryRoot();
        root.CopyRun("clean", RunId);
        root.PointCurrentAt(RunId);
        await Reader(root.Path).ReadAsync(default).ConfigureAwait(false);
        var path = System.IO.Path.Combine(root.Path, "runs", RunId, name);
        File.Move(path, path + ".real");
        File.CreateSymbolicLink(path, path + ".real");

        await Assert.ThrowsAsync<SnapshotUnavailableException>(() => Reader(root.Path).ReadAsync(default))
            .ConfigureAwait(false);
    }

    [Test]
    public async Task ARunsDirectoryThatIsASymbolicLinkIsUnavailable()
    {
        using var root = new TemporaryRoot();
        using var elsewhere = new TemporaryRoot();
        elsewhere.CopyRun("clean", RunId);
        Directory.Delete(System.IO.Path.Combine(root.Path, "runs"));
        Directory.CreateSymbolicLink(System.IO.Path.Combine(root.Path, "runs"), System.IO.Path.Combine(elsewhere.Path, "runs"));
        root.PointCurrentAt(RunId);

        await Assert.ThrowsAsync<SnapshotUnavailableException>(() => Reader(root.Path).ReadAsync(default))
            .ConfigureAwait(false);
        Assert.That((await Reader(elsewhere.Path, null).ReadPinnedAsync(RunId, default).ConfigureAwait(false)).SnapshotId,
            Is.EqualTo(RunId), "control: the same run read where it is");
    }

    [Test]
    public async Task ACurrentThatIsADirectoryIsUnavailable()
    {
        using var root = new TemporaryRoot();
        root.CopyRun("clean", RunId);
        Directory.CreateDirectory(System.IO.Path.Combine(root.Path, "current"));

        await Assert.ThrowsAsync<SnapshotUnavailableException>(() => Reader(root.Path).ReadAsync(default))
            .ConfigureAwait(false);
    }

    [TestCase("STARTED_AT=2026-11-05T12:00:00Z\n")]
    [TestCase("STARTED_AT=2026-11-05T12:00:00Z\nFINISHED_AT=2026-11-05T12:03:12Z")]
    [TestCase("STARTED_AT=2026-11-05T12:00:00Z\nSTARTED_AT=2026-11-05T12:00:00Z\nFINISHED_AT=2026-11-05T12:03:12Z\n")]
    [TestCase("STARTED_AT=2026-11-05 12:00:00\nFINISHED_AT=2026-11-05T12:03:12Z\n")]
    [TestCase("STARTED_AT=2026-11-05T12:00:00Z\r\nFINISHED_AT=2026-11-05T12:03:12Z\n")]
    [TestCase("started_at=2026-11-05T12:00:00Z\nFINISHED_AT=2026-11-05T12:03:12Z\n")]
    [TestCase("STARTED_AT=2026-11-05T12:00:00Z\nFINISHED_AT=2026-11-05T12:03:12Z\nAI_TOOLS_VERSION=café\n")]
    public async Task AMetaFileOutsideItsFormIsMetaMissing(string meta)
    {
        using var root = new TemporaryRoot();
        root.CopyRun("clean", RunId);
        root.PointCurrentAt(RunId);
        await File.WriteAllTextAsync(System.IO.Path.Combine(root.Path, "runs", RunId, "meta"), meta).ConfigureAwait(false);

        var snapshot = await Reader(root.Path).ReadAsync(default).ConfigureAwait(false);

        Assert.That(snapshot.Reports.Select(r => r.Outcome.ErrorCode), Is.All.EqualTo(ReportErrorCodes.MetaMissing));
    }

    [TestCase("0")]
    [TestCase("0\n\n")]
    [TestCase(" 0\n")]
    [TestCase("-1\n")]
    [TestCase("256\n")]
    [TestCase("")]
    public async Task AnExitFileOutsideItsFormIsExitUnreadable(string exit)
    {
        using var root = new TemporaryRoot();
        root.CopyRun("clean", RunId);
        root.PointCurrentAt(RunId);
        await File.WriteAllTextAsync(System.IO.Path.Combine(root.Path, "runs", RunId, "layout.exit"), exit)
            .ConfigureAwait(false);

        var snapshot = await Reader(root.Path).ReadAsync(default).ConfigureAwait(false);

        Assert.That(Outcome(snapshot, "layout"), Is.EqualTo((AtrVerdict.Malformed, ReportErrorCodes.ExitUnreadable, (int?)null)));
    }
}
