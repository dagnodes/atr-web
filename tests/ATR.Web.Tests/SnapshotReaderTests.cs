using System.Runtime.Versioning;
using ATR.Web.Platform.Paging;
using ATR.Web.ServiceInterface.Records;
using ATR.Web.ServiceModel.Types;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ATR.Web.Tests;

/// <summary>The reader over the captures tests/fixtures/snapshots/generate.sh writes, and over temporary roots that the
/// tests publish and prune as the collector does.</summary>
[TestFixture]
public sealed class SnapshotReaderTests
{
    private const string Version = "ai-tools-admin 1.42.0";
    private const string LayoutId = "20261105T120000Z";
    private const string LaterId = "20261105T121500Z";

    // The ids and starts generate.sh gives one run's captures.
    private static readonly (string Report, string Id, DateTimeOffset Start)[] RunCaptures =
    [
        ("layout", LayoutId, At(12, 0, 0)),
        ("post-upgrade", "20261105T120010Z", At(12, 0, 10)),
        ("assets", "20261105T120011Z", At(12, 0, 11)),
        ("status", "20261105T120012Z", At(12, 0, 12)),
        ("audit", "20261105T120016Z", At(12, 0, 16)),
    ];

    private static DateTimeOffset At(int hour, int minute, int second) => new(2026, 11, 5, hour, minute, second, TimeSpan.Zero);

    private static SnapshotReader Reader(string root, Action<string, int>? afterResolve = null,
        Action<string>? beforeFile = null, ILogger<SnapshotReader>? logger = null) =>
        new(Options.Create(new SnapshotsOptions { Root = root }), logger ?? NullLogger<SnapshotReader>.Instance)
        {
            AfterCurrentResolved = afterResolve,
            BeforeFileRead = beforeFile,
        };

    private static ReportDefinition Definition(string name) => ReportNames.All.Single(r => r.Name == name);

    private static Task<IReadOnlyList<ReportReading>> ReadFixtureAsync(string name) =>
        Reader(RepositoryPaths.Fixture(name)).ReadAllCurrentAsync(default);

    private static ReportReading Report(IReadOnlyList<ReportReading> readings, string name) =>
        readings.Single(r => r.Report.Name == name);

    private static (AtrReportVerdict, AtrSnapshotErrorCode?, int?) Outcome(IReadOnlyList<ReportReading> readings, string name)
    {
        var reading = Report(readings, name);
        return (reading.Outcome.Verdict, reading.Outcome.SnapshotErrorCode, reading.ExitCode);
    }

    private static (string?, DateTimeOffset?, string?) Capture(ReportReading reading) =>
        (reading.SnapshotId, reading.CollectedAt, reading.AtrVersion);

    [Test]
    public async Task EachReportIsReadFromItsOwnCapture()
    {
        var readings = await ReadFixtureAsync("clean").ConfigureAwait(false);
        var layout = Report(readings, "layout");
        var status = Report(readings, "status");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(readings.Select(r => r.Report), Is.EqualTo(ReportNames.All));
            Assert.That(readings.Select(Capture),
                Is.EqualTo(RunCaptures.Select(c => ((string?)c.Id, (DateTimeOffset?)c.Start, (string?)Version))));
            Assert.That(readings.Select(r => r.Outcome.Verdict), Is.All.EqualTo(AtrReportVerdict.Clean));
            Assert.That(layout.Records, Has.Count.EqualTo(2));
            Assert.That(layout.Outcome.Counts!.Ok, Is.EqualTo(2));
            Assert.That(layout.Command, Is.EqualTo(
                "/usr/local/libexec/ai-tools/ai-tools-admin system layout --check --all --format tsv"));
            Assert.That(layout.Stderr, Is.Null, "an empty standard error reads as none");
            Assert.That(Report(readings, "assets").Outcome.Counts!.Ok, Is.Zero, "a 0-byte stream is the clean result");
            Assert.That(status.Text, Does.StartWith("Agent Tools Restricted — host status\n"));
            Assert.That((status.Records, status.Outcome.Counts), Is.EqualTo(((IReadOnlyList<AtrRecord>?)null, (AtrRecordSeverityCounts?)null)));
        }
    }

    [Test]
    public async Task CapturesOfDifferentRunsKeepTheirOwnTimeAndVersion()
    {
        var readings = await ReadFixtureAsync("mixed").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Capture(Report(readings, "layout")), Is.EqualTo(((string?)LayoutId, (DateTimeOffset?)At(12, 0, 0), (string?)Version)));
            Assert.That(Capture(Report(readings, "post-upgrade")),
                Is.EqualTo(((string?)"20261105T103010Z", (DateTimeOffset?)At(10, 30, 10), (string?)"ai-tools-admin 1.41.0")));
            Assert.That(Capture(Report(readings, "assets")),
                Is.EqualTo(((string?)"20261105T120011Z", (DateTimeOffset?)At(12, 0, 11), (string?)null)), "an empty version line is none");
            Assert.That(Report(readings, "status").Outcome, Is.EqualTo(Verdicts.NotCollected));
            Assert.That(Capture(Report(readings, "status")), Is.EqualTo(((string?)null, (DateTimeOffset?)null, (string?)null)),
                "a report without a capture borrows no other report's");
            Assert.That(Capture(Report(readings, "audit")).Item2, Is.EqualTo(At(12, 15, 16)));
        }
    }

    [Test]
    public async Task FindingsCarryTheirCountsAndRawBytes()
    {
        var readings = await ReadFixtureAsync("findings").ConfigureAwait(false);
        var layout = Report(readings, "layout");
        var advisory = layout.Records!.Single(r => r.SeverityRaw is not null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Outcome(readings, "layout"), Is.EqualTo((AtrReportVerdict.Attention, (AtrSnapshotErrorCode?)null, (int?)4)));
            Assert.That((layout.Outcome.Counts!.Attention, layout.Outcome.Counts.Ok), Is.EqualTo((3, 1)),
                "the unknown severity counts as attention");
            Assert.That((advisory.Severity, advisory.SeverityRaw), Is.EqualTo((AtrRecordSeverity.Attention, "advisory")));
            Assert.That(advisory.Operator!.RawBase64, Is.Not.Null);
            Assert.That(advisory.Subject.Text, Is.EqualTo("/srv/a\tb"));
            Assert.That(layout.Records![1].Subject.RawBase64, Is.Not.Null);
            Assert.That(Report(readings, "post-upgrade").Records![0].Item.Select(c => c.Text),
                Is.EqualTo(new[] { "hooks", "PostToolUse" }));
            Assert.That(Outcome(readings, "status"), Is.EqualTo((AtrReportVerdict.Attention, (AtrSnapshotErrorCode?)null, (int?)4)));
        }
    }

    [Test]
    public async Task AnUnreadableCaptureKeepsItsVerdictAndStandardError()
    {
        var readings = await ReadFixtureAsync("unreadable").ConfigureAwait(false);
        var postUpgrade = Report(readings, "post-upgrade");
        var audit = Report(readings, "audit");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Outcome(readings, "layout"), Is.EqualTo((AtrReportVerdict.Unreadable, (AtrSnapshotErrorCode?)null, (int?)5)));
            Assert.That(postUpgrade.Outcome.Verdict, Is.EqualTo(AtrReportVerdict.Unreadable), "exit 5 without a row");
            Assert.That(postUpgrade.Outcome.Counts!.Unreadable, Is.Zero);
            Assert.That(Outcome(readings, "assets"), Is.EqualTo((AtrReportVerdict.Unreadable, (AtrSnapshotErrorCode?)null, (int?)5)));
            Assert.That((audit.Outcome.Verdict, audit.ExitCode, audit.Outcome.Counts),
                Is.EqualTo((AtrReportVerdict.Failed, (int?)1, (AtrRecordSeverityCounts?)null)));
            Assert.That(audit.Stderr, Is.EqualTo("ai-tools audit: the audit trail could not be read\n"));
        }
    }

    [Test]
    public async Task EachBrokenFileIsAMalformedReportAndTheRestAreRead()
    {
        var readings = await ReadFixtureAsync("malformed").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Outcome(readings, "layout"),
                Is.EqualTo((AtrReportVerdict.Malformed, (AtrSnapshotErrorCode?)AtrSnapshotErrorCode.StreamMalformed, (int?)0)), "a CR in the header");
            Assert.That(Outcome(readings, "post-upgrade"),
                Is.EqualTo((AtrReportVerdict.Malformed, (AtrSnapshotErrorCode?)AtrSnapshotErrorCode.ExitUnreadable, (int?)null)), "an exit file of 'four'");
            Assert.That(Outcome(readings, "assets"),
                Is.EqualTo((AtrReportVerdict.Malformed, (AtrSnapshotErrorCode?)AtrSnapshotErrorCode.StreamMalformed, (int?)0)), "no standard output file");
            Assert.That(Outcome(readings, "status"), Is.EqualTo((AtrReportVerdict.Clean, (AtrSnapshotErrorCode?)null, (int?)0)));
            Assert.That(Outcome(readings, "audit"), Is.EqualTo((AtrReportVerdict.NotCollected, (AtrSnapshotErrorCode?)null, (int?)null)),
                "a report without a capture");
            Assert.That(readings.Where(r => r.Outcome.Verdict == AtrReportVerdict.Malformed).Select(r => r.Outcome.Counts),
                Is.All.Null);
            Assert.That(Capture(Report(readings, "layout")), Is.EqualTo(((string?)LayoutId, (DateTimeOffset?)At(12, 0, 0), (string?)Version)),
                "a malformed stream keeps its capture's id and time");
        }
    }

    [Test]
    public async Task ARowStreamThatDisagreesWithItsExitIsMalformed()
    {
        var readings = await ReadFixtureAsync("exit-mismatch").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Outcome(readings, "layout"),
                Is.EqualTo((AtrReportVerdict.Malformed, (AtrSnapshotErrorCode?)AtrSnapshotErrorCode.ExitFoldMismatch, (int?)0)));
            Assert.That(Outcome(readings, "post-upgrade"),
                Is.EqualTo((AtrReportVerdict.Malformed, (AtrSnapshotErrorCode?)AtrSnapshotErrorCode.ExitFoldMismatch, (int?)4)));
            Assert.That(Outcome(readings, "assets"), Is.EqualTo((AtrReportVerdict.Attention, (AtrSnapshotErrorCode?)null, (int?)4)),
                "exit 4 without a row");
            Assert.That(Report(readings, "layout").Records, Is.Null);
        }
    }

    [Test]
    public async Task AHeaderOnlyStreamIsAReadingWithoutRows()
    {
        var readings = await ReadFixtureAsync("header-only").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Outcome(readings, "layout"), Is.EqualTo((AtrReportVerdict.Clean, (AtrSnapshotErrorCode?)null, (int?)0)));
            Assert.That(Outcome(readings, "post-upgrade"), Is.EqualTo((AtrReportVerdict.Attention, (AtrSnapshotErrorCode?)null, (int?)4)));
            Assert.That(Report(readings, "layout").Records, Is.Empty);
            Assert.That(Report(readings, "layout").Outcome.Counts, Is.Not.Null);
        }
    }

    [Test]
    public async Task ACaptureWithoutMetaIsMalformedAndKeepsItsIdAlone()
    {
        var readings = await ReadFixtureAsync("meta-missing").ConfigureAwait(false);
        var layout = Report(readings, "layout");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Outcome(readings, "layout"), Is.EqualTo((AtrReportVerdict.Malformed, (AtrSnapshotErrorCode?)AtrSnapshotErrorCode.MetaMissing, (int?)null)));
            Assert.That(Capture(layout), Is.EqualTo(((string?)LayoutId, (DateTimeOffset?)null, (string?)null)));
            Assert.That((layout.Command, layout.Stderr, layout.Records), Is.EqualTo(((string?)null, (string?)null, (IReadOnlyList<AtrRecord>?)null)));
            Assert.That(Outcome(readings, "post-upgrade"),
                Is.EqualTo((AtrReportVerdict.Malformed, (AtrSnapshotErrorCode?)AtrSnapshotErrorCode.ExitUnreadable, (int?)null)), "a capture of meta alone");
            Assert.That(Report(readings, "post-upgrade").CollectedAt, Is.EqualTo(At(12, 0, 10)));
            Assert.That(Outcome(readings, "status"), Is.EqualTo((AtrReportVerdict.Clean, (AtrSnapshotErrorCode?)null, (int?)0)),
                "the report beside it is read");
        }
    }

    [Test]
    public async Task ACaptureThatWasNeverPublishedIsNotRead()
    {
        var root = RepositoryPaths.Fixture("never-collected");
        var readings = await ReadFixtureAsync("never-collected").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Directory.Exists(Path.Combine(root, "reports", "layout", ".partial-" + LayoutId)), Is.True,
                "the fixture holds a capture being written");
            Assert.That(Directory.Exists(Path.Combine(root, "reports", "post-upgrade", "20261105T120010Z")), Is.True,
                "and a complete one renamed into place without a current");
            Assert.That(readings.Select(r => r.Outcome), Is.All.EqualTo(Verdicts.NotCollected));
            Assert.That(readings.Select(Capture), Is.All.EqualTo(((string?)null, (DateTimeOffset?)null, (string?)null)));
        }
    }

    [Test]
    public async Task ATimedOutCaptureIsFailedWithItsCode()
    {
        var readings = await ReadFixtureAsync("timed-out").ConfigureAwait(false);
        var layout = Report(readings, "layout");
        var status = Report(readings, "status");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Outcome(readings, "layout"), Is.EqualTo((AtrReportVerdict.Failed, (AtrSnapshotErrorCode?)AtrSnapshotErrorCode.TimedOut, (int?)137)));
            Assert.That((layout.Records, layout.Outcome.Counts), Is.EqualTo(((IReadOnlyList<AtrRecord>?)null, (AtrRecordSeverityCounts?)null)),
                "a stream cut off at its timeout is not a reading");
            Assert.That(Outcome(readings, "status"), Is.EqualTo((AtrReportVerdict.Failed, (AtrSnapshotErrorCode?)AtrSnapshotErrorCode.TimedOut, (int?)143)));
            Assert.That(status.Text, Is.EqualTo("Agent Tools Restricted — host status\n"), "what a text report wrote is shown");
            Assert.That(Outcome(readings, "post-upgrade"), Is.EqualTo((AtrReportVerdict.Clean, (AtrSnapshotErrorCode?)null, (int?)0)),
                "the report after it was published");
        }
    }

    /// <summary>A capture of <paramref name="report"/> from the fixture, published, with one of its files replaced
    /// by <paramref name="length"/> bytes: up to a byte past the stream bound the letter a, which is text and not
    /// a record stream, and a sparse file beyond it.</summary>
    private static TemporaryRoot RootWith(string fixture, string report, string file, long length)
    {
        var root = new TemporaryRoot();
        root.CopyCapture(fixture, report, LayoutId);
        root.Publish(report, LayoutId);
        using var stream = File.Create(Path.Combine(root.GetCapturePath(report, LayoutId), file));
        if (length <= SnapshotReader.MaxStreamBytes + 1)
        {
            stream.Write(Enumerable.Repeat((byte)'a', (int)length).ToArray());
        }
        else
        {
            // SetLength gives the file its length without writing a block, so the test does not build an array of
            // that length.
            stream.SetLength(length);
        }

        return root;
    }

    [Test]
    public void TheReadersStreamBoundIsTheCollectors()
    {
        var line = File.ReadLines(Path.Combine(RepositoryPaths.Root, "packaging", "atr-web-collector.sh"))
            .Single(text => text.StartsWith("readonly MAX_STREAM_BYTES=", StringComparison.Ordinal));
        var factors = line["readonly MAX_STREAM_BYTES=".Length..].Trim('$', '(', ')').Split('*')
            .Select(factor => int.Parse(factor.Trim(), System.Globalization.CultureInfo.InvariantCulture));
        Assert.That(factors.Aggregate(1, (product, factor) => product * factor), Is.EqualTo(SnapshotReader.MaxStreamBytes), line);
    }

    [Test]
    public async Task AStreamAtTheBoundIsReadWhole()
    {
        using var output = RootWith("clean", "status", "status.stdout", SnapshotReader.MaxStreamBytes);
        using var error = RootWith("clean", "status", "status.stderr", SnapshotReader.MaxStreamBytes);
        var withOutput = await Reader(output.Path).ReadCurrentAsync(Definition("status"), default).ConfigureAwait(false);
        var withError = await Reader(error.Path).ReadCurrentAsync(Definition("status"), default).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That((withOutput.Outcome.Verdict, withOutput.Text?.Length),
                Is.EqualTo((AtrReportVerdict.Clean, (int?)SnapshotReader.MaxStreamBytes)));
            Assert.That((withError.Outcome.Verdict, withError.Stderr?.Length),
                Is.EqualTo((AtrReportVerdict.Clean, (int?)SnapshotReader.MaxStreamBytes)));
        }
    }

    /// <summary>A byte past the bound, in either stream of a text or a records report: the report is malformed with
    /// the code of its own, and the stream past the bound is not read. What is within the bound is shown as for
    /// any report that is no reading: the standard error, and a text report's output, which is a page for
    /// a person. A records report has no records and no counts, as every malformed one. The capture stays the one
    /// the reading names, and the log says which stream it was.</summary>
    [TestCase("status", "stdout")]
    [TestCase("status", "stderr")]
    [TestCase("layout", "stdout")]
    [TestCase("layout", "stderr")]
    public async Task AStreamPastTheBoundIsMalformedAndWhatIsWithinItIsShown(string report, string stream)
    {
        const string warning = "a warning of the command\n";
        using var root = RootWith("clean", report, report + "." + stream, SnapshotReader.MaxStreamBytes + 1);
        var capture = root.GetCapturePath(report, LayoutId);
        var output = await File.ReadAllTextAsync(Path.Combine(
            RepositoryPaths.Fixture("clean"), "reports", report, "current", report + ".stdout")).ConfigureAwait(false);
        if (stream == "stdout")
        {
            await File.WriteAllTextAsync(Path.Combine(capture, report + ".stderr"), warning).ConfigureAwait(false);
        }

        var logger = new CapturingLogger<SnapshotReader>();
        var reading = await Reader(root.Path, logger: logger).ReadCurrentAsync(Definition(report), default).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(output, Is.Not.Empty, "the fixture's report wrote output");
            Assert.That((reading.Outcome.Verdict, reading.Outcome.SnapshotErrorCode, reading.ExitCode),
                Is.EqualTo((AtrReportVerdict.Malformed, (AtrSnapshotErrorCode?)AtrSnapshotErrorCode.StreamTooLarge, (int?)0)));
            Assert.That((reading.Outcome.Counts, reading.Records), Is.EqualTo(((AtrRecordSeverityCounts?)null,
                (IReadOnlyList<AtrRecord>?)null)), "no reading, so nothing counted and nothing paged");
            Assert.That(reading.Text, Is.EqualTo(report == "status" && stream == "stderr" ? output : null));
            Assert.That(reading.Stderr, Is.EqualTo(stream == "stdout" ? warning : null));
            Assert.That((reading.SnapshotId, reading.CollectedAt, reading.AtrVersion, reading.Command is not null),
                Is.EqualTo(((string?)LayoutId, (DateTimeOffset?)At(12, 0, 0), (string?)Version, true)));
            Assert.That(logger.Lines, Is.EqualTo(new[]
            {
                (LogLevel.Warning, $"Report {report} in snapshot {LayoutId} is malformed (StreamTooLarge): "
                    + (stream == "stdout" ? "standard output" : "standard error")
                    + $" is longer than {SnapshotReader.MaxStreamBytes} bytes and was not read"),
            }));
        }
    }

    /// <summary>Both streams past the bound: the log line names both, and neither is shown.</summary>
    [Test]
    public async Task BothStreamsPastTheBoundAreNamedInOneLine()
    {
        using var root = RootWith("clean", "status", "status.stdout", SnapshotReader.MaxStreamBytes + 1);
        await File.WriteAllBytesAsync(Path.Combine(root.GetCapturePath("status", LayoutId), "status.stderr"),
            new byte[SnapshotReader.MaxStreamBytes + 1]).ConfigureAwait(false);
        var logger = new CapturingLogger<SnapshotReader>();
        var reading = await Reader(root.Path, logger: logger).ReadCurrentAsync(Definition("status"), default)
            .ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That((reading.Outcome.SnapshotErrorCode, reading.Text, reading.Stderr),
                Is.EqualTo(((AtrSnapshotErrorCode?)AtrSnapshotErrorCode.StreamTooLarge, (string?)null, (string?)null)));
            Assert.That(logger.Lines, Is.EqualTo(new[]
            {
                (LogLevel.Warning, $"Report status in snapshot {LayoutId} is malformed (StreamTooLarge): "
                    + "standard output and standard error are longer than "
                    + $"{SnapshotReader.MaxStreamBytes} bytes and were not read"),
            }));
        }
    }

    /// <summary>The length decides before a byte is read: a sparse file of 8 GiB is answered as one byte past the
    /// bound is. Read whole, it would need an array longer than <c>Array.MaxLength</c>.</summary>
    [Test]
    public async Task AStreamFarPastTheBoundIsNotRead()
    {
        using var root = RootWith("clean", "status", "status.stdout", 8L * 1024 * 1024 * 1024);
        var reading = await Reader(root.Path).ReadCurrentAsync(Definition("status"), default).ConfigureAwait(false);
        Assert.That((reading.Outcome.Verdict, reading.Outcome.SnapshotErrorCode, reading.Text),
            Is.EqualTo((AtrReportVerdict.Malformed, (AtrSnapshotErrorCode?)AtrSnapshotErrorCode.StreamTooLarge, (string?)null)));
    }

    /// <summary>What a command wrote until its timeout is shown only where it was read: a stream past the bound
    /// outweighs the timeout's mark, as a damaged exit does.</summary>
    [Test]
    public async Task AStreamPastTheBoundOutweighsATimeoutMark()
    {
        using var root = RootWith("timed-out", "layout", "layout.stderr", SnapshotReader.MaxStreamBytes + 1);
        var reading = await Reader(root.Path).ReadCurrentAsync(Definition("layout"), default).ConfigureAwait(false);
        Assert.That((reading.Outcome.Verdict, reading.Outcome.SnapshotErrorCode, reading.ExitCode),
            Is.EqualTo((AtrReportVerdict.Malformed, (AtrSnapshotErrorCode?)AtrSnapshotErrorCode.StreamTooLarge, (int?)137)));
    }

    /// <summary>A <c>meta</c> in its form of exactly <paramref name="length"/> bytes: the two required keys and one
    /// the reader skips.</summary>
    private static string Meta(int length)
    {
        const string head = "STARTED_AT=2026-11-05T12:00:00Z\nFINISHED_AT=2026-11-05T12:00:05Z\nNOTE=";
        return head + new string('a', length - head.Length - 1) + "\n";
    }

    /// <summary>The collector's own files have bounds of their own, each well above what the collector writes, and
    /// each exact: a file at its bound is read, and one byte more is not. A longer <c>meta</c> or <c>.exit</c> is
    /// one that is not in its form, a longer <c>.cmd</c> is left out of a report that is otherwise read, and the
    /// log names the file and its bound, which for <c>.exit</c> is the one sign that the file was not read: five
    /// bytes do not parse as a status either way.</summary>
    [TestCase("meta", 4096, false)]
    [TestCase("meta", 4097, true)]
    [TestCase("status.exit", 4, false)]
    [TestCase("status.exit", 5, true)]
    [TestCase("status.cmd", 4096, false)]
    [TestCase("status.cmd", 4097, true)]
    public async Task ACollectorsOwnFileIsReadAtItsBoundAndNotPastIt(string file, int length, bool past)
    {
        using var root = RootWith("clean", "status", file, length);
        var path = Path.Combine(root.GetCapturePath("status", LayoutId), file);
        if (file == "meta")
        {
            await File.WriteAllTextAsync(path, Meta(length)).ConfigureAwait(false);
        }
        else if (file == "status.exit")
        {
            await File.WriteAllTextAsync(path, length == 4 ? "255\n" : "0255\n").ConfigureAwait(false);
        }

        var logger = new CapturingLogger<SnapshotReader>();
        var reading = await Reader(root.Path, logger: logger).ReadCurrentAsync(Definition("status"), default).ConfigureAwait(false);
        var outcome = (reading.Outcome.Verdict, reading.Outcome.SnapshotErrorCode, reading.ExitCode, reading.Command?.Length);
        var tooLarge = (LogLevel.Warning,
            $"Report status in snapshot {LayoutId}: {file} is longer than {length - 1} bytes and is not read");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(new FileInfo(path).Length, Is.EqualTo(length));
            Assert.That(outcome, Is.EqualTo((file, past) switch
            {
                ("meta", true) => (AtrReportVerdict.Malformed, (AtrSnapshotErrorCode?)AtrSnapshotErrorCode.MetaMissing, null, null),
                ("status.exit", true) => (AtrReportVerdict.Malformed, (AtrSnapshotErrorCode?)AtrSnapshotErrorCode.ExitUnreadable, null, (int?)49),
                ("status.exit", false) => (AtrReportVerdict.Failed, null, 255, 49),
                ("status.cmd", true) => (AtrReportVerdict.Clean, null, 0, null),
                ("status.cmd", false) => (AtrReportVerdict.Clean, null, 0, 4096),
                _ => (AtrReportVerdict.Clean, (AtrSnapshotErrorCode?)null, (int?)0, (int?)49),
            }));
            Assert.That(logger.Lines.Contains(tooLarge), Is.EqualTo(past), string.Join("\n", logger.Lines));
        }
    }

    /// <summary>A sparse file of 8 GiB in place of each small file: refused by its length, where a read of it
    /// would need an array longer than <c>Array.MaxLength</c>.</summary>
    [TestCase("meta", AtrSnapshotErrorCode.MetaMissing)]
    [TestCase("status.exit", AtrSnapshotErrorCode.ExitUnreadable)]
    public async Task ACollectorsOwnFileFarPastItsBoundIsNotRead(string file, AtrSnapshotErrorCode code)
    {
        using var root = RootWith("clean", "status", file, 8L * 1024 * 1024 * 1024);
        var reading = await Reader(root.Path).ReadCurrentAsync(Definition("status"), default).ConfigureAwait(false);
        Assert.That((reading.Outcome.Verdict, reading.Outcome.SnapshotErrorCode), Is.EqualTo((AtrReportVerdict.Malformed, (AtrSnapshotErrorCode?)code)));
    }

    [TestCase("")]
    [TestCase("timeout\n")]
    public async Task ADamagedExitOutweighsATimeoutMark(string exit)
    {
        // The collector writes .exit before meta, so a capture with the mark and without a readable status is damaged,
        // not timed out.
        using var root = new TemporaryRoot();
        root.CopyCapture("timed-out", "layout", LayoutId);
        root.Publish("layout", LayoutId);
        var path = Path.Combine(root.GetCapturePath("layout", LayoutId), "layout.exit");
        if (exit.Length == 0)
        {
            File.Delete(path);
        }
        else
        {
            await File.WriteAllTextAsync(path, exit).ConfigureAwait(false);
        }

        var reading = await Reader(root.Path).ReadCurrentAsync(Definition("layout"), default).ConfigureAwait(false);

        Assert.That((reading.Outcome.Verdict, reading.Outcome.SnapshotErrorCode, reading.ExitCode),
            Is.EqualTo((AtrReportVerdict.Malformed, (AtrSnapshotErrorCode?)AtrSnapshotErrorCode.ExitUnreadable, (int?)null)));
    }

    [Test]
    public async Task AReportsDanglingCurrentIsUnavailableAfterTheSecondResolveAndTheOthersAreRead()
    {
        var root = RepositoryPaths.Fixture("vanished");
        var attempts = new List<(string, int)>();
        var reader = Reader(root, (report, attempt) => attempts.Add((report, attempt)));
        Assert.That(File.ResolveLinkTarget(Path.Combine(root, "reports", "layout", "current"), false),
            Is.Not.Null, "the fixture's current is a link");

        var thrown = await Assert.ThrowsAsync<SnapshotUnavailableException>(() => reader.ReadCurrentAsync(Definition("layout"), default))
            .ConfigureAwait(false);
        var status = await reader.ReadCurrentAsync(Definition("status"), default).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(attempts, Is.EqualTo(new[] { ("layout", 1), ("layout", 2), ("status", 1) }));
            Assert.That(thrown!.InnerException, Is.InstanceOf<IOException>());
            Assert.That(thrown.StatusCode, Is.EqualTo(503));
            Assert.That(status.Outcome.Verdict, Is.EqualTo(AtrReportVerdict.Clean));
        }

        await Assert.ThrowsAsync<SnapshotUnavailableException>(() => reader.ReadAllCurrentAsync(default), "the list needs every report")
            .ConfigureAwait(false);
    }

    [Test]
    public async Task ACapturePrunedAfterTheResolveIsReadFromTheCaptureCurrentNowNames()
    {
        using var root = new TemporaryRoot();
        root.CopyCapture("clean", "layout", LayoutId);
        root.CopyCapture("findings", "layout", LaterId);
        root.Publish("layout", LayoutId);
        var reader = Reader(root.Path, (_, attempt) =>
        {
            if (attempt == 1)
            {
                // The collector's swap and prune, between the reader's resolve and its read.
                root.Publish("layout", LaterId);
                root.Prune("layout", LayoutId);
            }
        });

        var reading = await reader.ReadCurrentAsync(Definition("layout"), default).ConfigureAwait(false);

        Assert.That((reading.SnapshotId, reading.Outcome.Verdict), Is.EqualTo(((string?)LaterId, AtrReportVerdict.Attention)));
    }

    [Test]
    public async Task ACapturePrunedBetweenTwoOfItsFilesIsReadAgainFromTheNewOne()
    {
        using var root = new TemporaryRoot();
        root.CopyCapture("clean", "layout", LayoutId);
        root.CopyCapture("findings", "layout", LaterId);
        root.Publish("layout", LayoutId);
        var pruned = false;
        var reader = Reader(root.Path, beforeFile: name =>
        {
            if (name == "layout.stdout" && !pruned)
            {
                pruned = true;
                root.Publish("layout", LaterId);
                root.Prune("layout", LayoutId);
            }
        });

        var reading = await reader.ReadCurrentAsync(Definition("layout"), default).ConfigureAwait(false);

        Assert.That((reading.SnapshotId, reading.Outcome.Verdict), Is.EqualTo(((string?)LaterId, AtrReportVerdict.Attention)),
            "meta and the exit were read from the first capture, and the read starts again rather than mixing them");
    }

    [Test]
    public async Task AMissingRootIsUnavailableAndAMissingReportsDirectoryIsNotCollected()
    {
        using var root = new TemporaryRoot();
        Directory.Delete(Path.Combine(root.Path, "reports"));

        var readings = await Reader(root.Path).ReadAllCurrentAsync(default).ConfigureAwait(false);

        Assert.That(readings.Select(r => r.Outcome), Is.All.EqualTo(Verdicts.NotCollected));
        await Assert.ThrowsAsync<SnapshotUnavailableException>(() =>
            Reader(Path.Combine(root.Path, "absent")).ReadAllCurrentAsync(default)).ConfigureAwait(false);
    }

    [TestCase("../layout/" + LayoutId)]
    [TestCase("./" + LayoutId)]
    [TestCase("/etc")]
    [TestCase("latest")]
    [TestCase(LayoutId + "/")]
    [TestCase(LayoutId + "\n")]
    [TestCase("../../../clean/reports/layout/" + LayoutId)]
    public async Task ACurrentLinkWithAnotherTextIsUnavailableWithoutAnotherAttempt(string target)
    {
        using var root = new TemporaryRoot();
        root.CopyCapture("clean", "layout", LayoutId);
        File.CreateSymbolicLink(Path.Combine(root.GetReportDirectoryPath("layout"), "current"), target);
        var attempts = new List<(string, int)>();

        await Assert.ThrowsAsync<SnapshotUnavailableException>(() =>
            Reader(root.Path, (report, attempt) => attempts.Add((report, attempt))).ReadCurrentAsync(Definition("layout"), default))
            .ConfigureAwait(false);
        Assert.That(attempts, Is.Empty);
    }

    [TestCase("reports")]
    [TestCase("reports/layout")]
    [TestCase("reports/layout/" + LayoutId)]
    [TestCase("reports/layout/" + LayoutId + "/layout.stdout")]
    [TestCase("reports/layout/" + LayoutId + "/meta")]
    public async Task ALinkAtAnotherLevelIsUnavailable(string entry)
    {
        using var root = new TemporaryRoot();
        root.CopyCapture("clean", "layout", LayoutId);
        root.Publish("layout", LayoutId);
        var control = await Reader(root.Path).ReadCurrentAsync(Definition("layout"), default).ConfigureAwait(false);
        var path = Path.Combine(root.Path, entry);
        Directory.Move(path, path + ".real");
        File.CreateSymbolicLink(path, path + ".real");

        Assert.That(control.Outcome.Verdict, Is.EqualTo(AtrReportVerdict.Clean), "control: the same tree without the link");
        await Assert.ThrowsAsync<SnapshotUnavailableException>(() =>
            Reader(root.Path).ReadCurrentAsync(Definition("layout"), default)).ConfigureAwait(false);
    }

    [TestCase("reports/layout/current", true)]
    [TestCase("reports/layout/current", false)]
    [TestCase("reports/layout/" + LayoutId, false)]
    [TestCase("reports/layout/" + LayoutId + "/layout.exit", true)]
    [TestCase("reports/layout", false)]
    public async Task AnEntryOfAnotherKindIsUnavailable(string entry, bool directory)
    {
        using var root = new TemporaryRoot();
        root.CopyCapture("clean", "layout", LayoutId);
        root.Publish("layout", LayoutId);
        var path = Path.Combine(root.Path, entry);
        if (new FileInfo(path).LinkTarget is not null || File.Exists(path))
        {
            File.Delete(path);
        }
        else
        {
            Directory.Delete(path, recursive: true);
        }

        if (directory)
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            await File.WriteAllTextAsync(path, "0\n").ConfigureAwait(false);
        }

        await Assert.ThrowsAsync<SnapshotUnavailableException>(() =>
            Reader(root.Path).ReadCurrentAsync(Definition("layout"), default)).ConfigureAwait(false);
    }

    [Test]
    [UnsupportedOSPlatform("windows")]
    public async Task AReportDirectoryThatDoesNotOpenIsUnavailableAndNotAbsent()
    {
        using var root = new TemporaryRoot();
        root.CopyCapture("findings", "layout", LayoutId);
        root.Publish("layout", LayoutId);
        var directory = root.GetReportDirectoryPath("layout");
        File.SetUnixFileMode(directory, UnixFileMode.None);
        try
        {
            try
            {
                _ = Directory.GetFileSystemEntries(directory);
                Assert.Ignore("this account opens a directory of mode 000 (root)");
            }
            catch (UnauthorizedAccessException)
            {
            }

            var reader = Reader(root.Path);
            await Assert.ThrowsAsync<SnapshotUnavailableException>(() =>
                reader.ReadCurrentAsync(Definition("layout"), default)).ConfigureAwait(false);
            await Assert.ThrowsAsync<SnapshotUnavailableException>(() =>
                reader.ReadPinnedAsync(Definition("layout"), LayoutId, default)).ConfigureAwait(false);
        }
        finally
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Test]
    public async Task APinReadsAPublishedCaptureCurrentNoLongerNames()
    {
        using var root = new TemporaryRoot();
        root.CopyCapture("findings", "layout", LayoutId);
        root.CopyCapture("clean", "layout", LaterId);
        root.Publish("layout", LaterId);

        var pinned = await Reader(root.Path).ReadPinnedAsync(Definition("layout"), LayoutId, default).ConfigureAwait(false);

        Assert.That((pinned.SnapshotId, pinned.Outcome.Verdict), Is.EqualTo(((string?)LayoutId, AtrReportVerdict.Attention)));
    }

    [Test]
    public async Task APinThatWasNeverPublishedIsGone()
    {
        using var root = new TemporaryRoot();
        root.CopyCapture("findings", "layout", LayoutId);
        root.CopyCapture("clean", "layout", LaterId);
        root.Publish("layout", LayoutId);
        root.CopyCapture("clean", "post-upgrade", LayoutId);

        var reader = Reader(root.Path);
        await Assert.ThrowsAsync<CursorExpiredException>(() =>
            reader.ReadPinnedAsync(Definition("layout"), LaterId, default), "a capture newer than current").ConfigureAwait(false);
        await Assert.ThrowsAsync<CursorExpiredException>(() =>
            reader.ReadPinnedAsync(Definition("post-upgrade"), LayoutId, default), "a report without current").ConfigureAwait(false);
        await Assert.ThrowsAsync<CursorExpiredException>(() =>
            reader.ReadPinnedAsync(Definition("assets"), LayoutId, default), "a report without a directory").ConfigureAwait(false);
        Assert.That((await reader.ReadCurrentAsync(Definition("layout"), default).ConfigureAwait(false)).SnapshotId,
            Is.EqualTo(LayoutId), "control: current reads its capture");
    }

    [Test]
    public async Task APinNamesACaptureOfItsOwnReport()
    {
        using var root = new TemporaryRoot();
        root.CopyCapture("findings", "layout", LayoutId);
        root.Publish("layout", LayoutId);
        root.CopyCapture("clean", "post-upgrade", LaterId);
        root.Publish("post-upgrade", LaterId);
        root.CopyCapture("clean", "assets", LayoutId);
        root.Publish("assets", LayoutId);

        var reader = Reader(root.Path);
        var assets = await reader.ReadPinnedAsync(Definition("assets"), LayoutId, default).ConfigureAwait(false);
        var layout = await reader.ReadPinnedAsync(Definition("layout"), LayoutId, default).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That((layout.Report.Name, layout.Outcome.Verdict), Is.EqualTo(("layout", AtrReportVerdict.Attention)));
            Assert.That((assets.Report.Name, assets.Outcome.Verdict), Is.EqualTo(("assets", AtrReportVerdict.Clean)),
                "one id in two reports names two captures");
        }

        await Assert.ThrowsAsync<CursorExpiredException>(() =>
            reader.ReadPinnedAsync(Definition("post-upgrade"), LayoutId, default),
            "an id another report holds is not searched for").ConfigureAwait(false);
    }

    [Test]
    public async Task APinPrunedWhileItIsReadIsGone()
    {
        using var root = new TemporaryRoot();
        root.CopyCapture("findings", "layout", LayoutId);
        root.CopyCapture("clean", "layout", LaterId);
        root.Publish("layout", LaterId);
        var reader = Reader(root.Path, beforeFile: name =>
        {
            if (name == "layout.stdout")
            {
                root.Prune("layout", LayoutId);
            }
        });

        await Assert.ThrowsAsync<CursorExpiredException>(() =>
            reader.ReadPinnedAsync(Definition("layout"), LayoutId, default)).ConfigureAwait(false);
    }

    [Test]
    public async Task APinUnderAMissingRootIsUnavailable()
    {
        using var root = new TemporaryRoot();
        await Assert.ThrowsAsync<SnapshotUnavailableException>(() =>
            Reader(Path.Combine(root.Path, "absent")).ReadPinnedAsync(Definition("layout"), LayoutId, default))
            .ConfigureAwait(false);
    }

    [TestCase("STARTED_AT=2026-11-05T12:00:00Z\n")]
    [TestCase("STARTED_AT=2026-11-05T12:00:00Z\nFINISHED_AT=2026-11-05T12:03:12Z")]
    [TestCase("STARTED_AT=2026-11-05T12:00:00Z\nSTARTED_AT=2026-11-05T12:00:00Z\nFINISHED_AT=2026-11-05T12:03:12Z\n")]
    [TestCase("STARTED_AT=2026-11-05 12:00:00\nFINISHED_AT=2026-11-05T12:03:12Z\n")]
    [TestCase("STARTED_AT=2026-11-05T12:00:00Z\r\nFINISHED_AT=2026-11-05T12:03:12Z\n")]
    [TestCase("started_at=2026-11-05T12:00:00Z\nFINISHED_AT=2026-11-05T12:03:12Z\n")]
    [TestCase("STARTED_AT=2026-11-05T12:00:00Z\nFINISHED_AT=2026-11-05T12:03:12Z\nAI_TOOLS_VERSION=café\n")]
    [TestCase("STARTED_AT=2026-11-05T12:00:00Z\nFINISHED_AT=2026-11-05T12:03:12Z\nTIMED_OUT_AFTER=0\n")]
    [TestCase("STARTED_AT=2026-11-05T12:00:00Z\nFINISHED_AT=2026-11-05T12:03:12Z\nTIMED_OUT_AFTER=\n")]
    [TestCase("STARTED_AT=2026-11-05T12:00:00Z\nFINISHED_AT=2026-11-05T12:03:12Z\nTIMED_OUT_AFTER=90s\n")]
    [TestCase("STARTED_AT=2026-11-05T12:00:00Z\nFINISHED_AT=2026-11-05T12:03:12Z\nTIMED_OUT_AFTER=100000\n")]
    public async Task AMetaFileOutsideItsFormIsMetaMissing(string meta)
    {
        using var root = new TemporaryRoot();
        root.CopyCapture("clean", "layout", LayoutId);
        root.Publish("layout", LayoutId);
        await File.WriteAllTextAsync(Path.Combine(root.GetCapturePath("layout", LayoutId), "meta"), meta).ConfigureAwait(false);

        var reading = await Reader(root.Path).ReadCurrentAsync(Definition("layout"), default).ConfigureAwait(false);

        Assert.That((reading.Outcome.SnapshotErrorCode, reading.SnapshotId), Is.EqualTo(((AtrSnapshotErrorCode?)AtrSnapshotErrorCode.MetaMissing, (string?)LayoutId)));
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
        root.CopyCapture("clean", "layout", LayoutId);
        root.Publish("layout", LayoutId);
        await File.WriteAllTextAsync(Path.Combine(root.GetCapturePath("layout", LayoutId), "layout.exit"), exit)
            .ConfigureAwait(false);

        var reading = await Reader(root.Path).ReadCurrentAsync(Definition("layout"), default).ConfigureAwait(false);

        Assert.That((reading.Outcome.Verdict, reading.Outcome.SnapshotErrorCode, reading.ExitCode),
            Is.EqualTo((AtrReportVerdict.Malformed, (AtrSnapshotErrorCode?)AtrSnapshotErrorCode.ExitUnreadable, (int?)null)));
    }
}
