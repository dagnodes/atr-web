using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ATR.Web.Platform.Paging;
using ATR.Web.ServiceModel.Types;
using DagNodes.ATR.Contracts.Records;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ATR.Web.ServiceInterface.Records;

/// <summary>
/// Reads the run that <c>Snapshots:Root/current</c> links to. The directory is root-written and is the one input the
/// backend trusts, so every file in it is parsed strictly and a file that breaks its form yields a
/// <see cref="AtrVerdict.Malformed"/> report, never an exception.
/// </summary>
/// <remarks>
/// <para><c>current</c> is resolved once per call and every file is read under the run directory it names, so one
/// response describes one run. The collector writes a run's <c>meta</c> last, swaps <c>current</c> atomically and
/// keeps a run for an hour after it is replaced; a run that disappears while it is read was pruned under a reader that
/// had resolved it before the swap. On an <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> the
/// reader resolves <c>current</c> once more, and a second failure throws <see cref="SnapshotUnavailableException"/>.
/// A <c>current</c> that is absent means no run was collected; one that is not a symbolic link to
/// <c>runs/&lt;yyyyMMddTHHmmssZ&gt;</c> throws <see cref="SnapshotUnavailableException"/> at once.</para>
/// <para>The collector does not create a symbolic link under <c>runs/</c>, so <c>runs</c>, a run directory or a file in
/// a run that is one throws <see cref="SnapshotUnavailableException"/>: the reader does not follow a link out of the
/// snapshot root.</para>
/// <para>Within a run, a report with no <c>.exit</c> and no other file is <see cref="AtrVerdict.NotCollected"/>; the run's
/// <c>STARTED_AT</c> is each report's <c>collectedAt</c>, the earliest moment any of them can have been read.</para>
/// </remarks>
public sealed partial class SnapshotReader(IOptions<SnapshotsOptions> options, ILogger<SnapshotReader> logger)
{
    private const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";
    private const string RunsPrefix = "runs/";

    // The 410's text for the client, which the paging contract leaves to the list that is read.
    private const string RunNoLongerKept =
        "The snapshot this request reads is no longer kept; start again from the first page.";

    private readonly string _root = options.Value.Root;

    /// <summary>Called between resolving <c>current</c> and reading the run, so a test can swap the run.</summary>
    internal Action<int>? AfterResolve { get; init; }

    public async Task<Snapshot> ReadAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var runId = ResolveCurrent();
                AfterResolve?.Invoke(attempt);
                return runId is null
                    ? new Snapshot(null, null, null,
                        ReportNames.All.Select(report => NotCollected(report, null)).ToList())
                    : await ReadRunAsync(runId, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (attempt == 2)
                {
                    throw new SnapshotUnavailableException(exception);
                }

                Log.ReResolving(logger, exception);
            }
        }
    }

    /// <summary>
    /// Reads the run <paramref name="runId"/> names, whatever <c>current</c> links to, so the pages of one cursor walk
    /// describe one run. Throws <see cref="CursorExpiredException"/> when the run is absent or is pruned while it is
    /// read, and <see cref="SnapshotUnavailableException"/> for any other read failure; there is no re-resolve, since
    /// the run is fixed.
    /// </summary>
    public async Task<Snapshot> ReadPinnedAsync(string runId, CancellationToken cancellationToken)
    {
        if (!RunIdPattern().IsMatch(runId))
        {
            throw new ArgumentException("A run id is yyyyMMddTHHmmssZ.", nameof(runId));
        }

        try
        {
            if (!Directory.Exists(_root))
            {
                throw new DirectoryNotFoundException("The snapshot root does not exist.");
            }

            return await ReadRunAsync(runId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (Directory.Exists(_root) && !Directory.Exists(Path.Combine(_root, "runs", runId)))
            {
                throw new CursorExpiredException(RunNoLongerKept, exception);
            }

            throw new SnapshotUnavailableException(exception);
        }
    }

    /// <summary>Returns the run id <c>current</c> names, or null when <c>current</c> does not exist.</summary>
    private string? ResolveCurrent()
    {
        if (!Directory.Exists(_root))
        {
            throw new DirectoryNotFoundException("The snapshot root does not exist.");
        }

        var current = new FileInfo(Path.Combine(_root, "current"));
        var target = current.LinkTarget;
        if (target is null)
        {
            if (current.Exists || Directory.Exists(current.FullName))
            {
                throw new SnapshotUnavailableException("The report snapshot is not in its expected form.",
                    new InvalidDataException("current is not a symbolic link"));
            }

            return null;
        }

        var runId = target.StartsWith(RunsPrefix, StringComparison.Ordinal) ? target[RunsPrefix.Length..] : "";
        if (!RunIdPattern().IsMatch(runId))
        {
            throw new SnapshotUnavailableException("The report snapshot is not in its expected form.",
                new InvalidDataException("current does not link to runs/<yyyyMMddTHHmmssZ>"));
        }

        return runId;
    }

    private async Task<Snapshot> ReadRunAsync(string runId, CancellationToken cancellationToken)
    {
        var runs = new DirectoryInfo(Path.Combine(_root, "runs"));
        var runDirectory = new DirectoryInfo(Path.Combine(runs.FullName, runId));
        if (!runDirectory.Exists)
        {
            throw new DirectoryNotFoundException("The run current links to does not exist.");
        }

        if (runs.LinkTarget is not null || runDirectory.LinkTarget is not null)
        {
            throw new SnapshotUnavailableException("The report snapshot is not in its expected form.",
                new InvalidDataException("runs or the run directory is a symbolic link"));
        }

        var meta = ParseMeta(await TryReadAsync(runDirectory, "meta", cancellationToken).ConfigureAwait(false));
        if (meta is null)
        {
            Log.MetaMissing(logger, runId);
            var malformed = ReportNames.All
                .Select(report => new ReportReading(report, Verdicts.Malformed(ReportErrorCodes.MetaMissing),
                    null, null, null, null, null, null))
                .ToList();
            return new Snapshot(runId, null, null, malformed);
        }

        var reports = new List<ReportReading>(ReportNames.All.Count);
        foreach (var report in ReportNames.All)
        {
            reports.Add(await ReadReportAsync(runDirectory, runId, report, meta.StartedAt, cancellationToken)
                .ConfigureAwait(false));
        }

        return new Snapshot(runId, meta.StartedAt, meta.AtrVersion, reports);
    }

    private async Task<ReportReading> ReadReportAsync(DirectoryInfo run, string runId, ReportDefinition report,
        DateTimeOffset collectedAt, CancellationToken cancellationToken)
    {
        var exitBytes = await TryReadAsync(run, report.Name + ".exit", cancellationToken).ConfigureAwait(false);
        var stdout = await TryReadAsync(run, report.Name + ".stdout", cancellationToken).ConfigureAwait(false);
        var stderr = await TryReadAsync(run, report.Name + ".stderr", cancellationToken).ConfigureAwait(false);
        var command = await TryReadAsync(run, report.Name + ".cmd", cancellationToken).ConfigureAwait(false);
        if (exitBytes is null && stdout is null && stderr is null && command is null)
        {
            return NotCollected(report, collectedAt);
        }

        var stderrText = stderr is null || stderr.Length == 0 ? null : RecordMapping.Display(stderr);
        var commandText = command is null ? null : RecordMapping.Display(command).TrimEnd('\n');
        ReportReading Reading(ReportOutcome outcome, int? exitCode, IReadOnlyList<AtrRecordInfo>? records, string? text) =>
            new(report, outcome, exitCode, collectedAt, records, text, stderrText, commandText);

        var exitCode = ParseExit(exitBytes);
        if (exitCode is null)
        {
            Log.ReportMalformed(logger, report.Name, runId, ReportErrorCodes.ExitUnreadable, "no decimal exit status");
            return Reading(Verdicts.Malformed(ReportErrorCodes.ExitUnreadable), null, null, null);
        }

        if (stdout is null)
        {
            Log.ReportMalformed(logger, report.Name, runId, ReportErrorCodes.StreamMalformed, "no standard output file");
            return Reading(Verdicts.Malformed(ReportErrorCodes.StreamMalformed), exitCode, null, null);
        }

        if (report.Kind == AtrReportKind.Text)
        {
            return Reading(Verdicts.ForText(exitCode.Value), exitCode, null, RecordMapping.Display(stdout));
        }

        if (exitCode is not (0 or 4 or 5))
        {
            // Not a reading: whatever the command printed is not counted.
            return Reading(Verdicts.ForRecords(exitCode.Value, []), exitCode, null, null);
        }

        List<Dictionary<string, byte[]>> rows;
        List<AtrRecordInfo> records;
        try
        {
            rows = RecordStream.Read(stdout);
            records = rows.Select(RecordMapping.ToInfo).ToList();
        }
        catch (FormatException exception)
        {
            Log.ReportMalformed(logger, report.Name, runId, ReportErrorCodes.StreamMalformed, exception.Message);
            return Reading(Verdicts.Malformed(ReportErrorCodes.StreamMalformed), exitCode, null, null);
        }

        var outcome = Verdicts.ForRecords(exitCode.Value,
            rows.Select(row => RecordSeverities.FromField(row["severity"])).ToList());
        if (outcome.Verdict == AtrVerdict.Malformed)
        {
            Log.ReportMalformed(logger, report.Name, runId, outcome.ErrorCode!, "the exit status differs from the fold");
            return Reading(outcome, exitCode, null, null);
        }

        return Reading(outcome, exitCode, records, null);
    }

    /// <summary>Returns the file's bytes, or null when it does not exist in a run directory that still does. A file
    /// missing because the run itself is gone rethrows, so <see cref="ReadAsync"/> resolves again.</summary>
    private static async Task<byte[]?> TryReadAsync(DirectoryInfo run, string name, CancellationToken cancellationToken)
    {
        var path = Path.Combine(run.FullName, name);
        if (new FileInfo(path).LinkTarget is not null)
        {
            throw new SnapshotUnavailableException("The report snapshot is not in its expected form.",
                new InvalidDataException(name + " is a symbolic link"));
        }

        try
        {
            return await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            run.Refresh();
            if (!run.Exists)
            {
                throw;
            }

            return null;
        }
    }

    private static ReportReading NotCollected(ReportDefinition report, DateTimeOffset? collectedAt) =>
        new(report, Verdicts.NotCollected, null, collectedAt, null, null, null, null);

    /// <summary>Parses <c>.exit</c>: a decimal status 0–255 and one line feed, nothing else.</summary>
    private static int? ParseExit(byte[]? bytes)
    {
        if (bytes is not { Length: >= 2 and <= 4 } || bytes[^1] != (byte)'\n'
            || bytes[..^1].Any(b => b is < (byte)'0' or > (byte)'9'))
        {
            return null;
        }

        var value = int.Parse(bytes.AsSpan(0, bytes.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture);
        return value <= 255 ? value : null;
    }

    private sealed record RunMeta(DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string? AtrVersion);

    /// <summary>
    /// Parses <c>meta</c>: <c>KEY=value</c> lines, each ending in a line feed, keys <c>[A-Z_]+</c> appearing once, values
    /// printable ASCII. <c>STARTED_AT</c> and <c>FINISHED_AT</c> are required UTC timestamps; a key this reader does not
    /// know is skipped, so the collector can add one. Returns null for a file that breaks any of these rules.
    /// </summary>
    private static RunMeta? ParseMeta(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0 || bytes[^1] != (byte)'\n'
            || bytes.Any(b => b != (byte)'\n' && b is < 0x20 or > 0x7e))
        {
            return null;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in Encoding.ASCII.GetString(bytes, 0, bytes.Length - 1).Split('\n'))
        {
            var match = MetaLinePattern().Match(line);
            if (!match.Success || !values.TryAdd(match.Groups["key"].Value, match.Groups["value"].Value))
            {
                return null;
            }
        }

        var started = ParseTimestamp(values.GetValueOrDefault("STARTED_AT"));
        var finished = ParseTimestamp(values.GetValueOrDefault("FINISHED_AT"));
        if (started is null || finished is null)
        {
            return null;
        }

        var version = values.GetValueOrDefault("AI_TOOLS_VERSION");
        return new RunMeta(started.Value, finished.Value, string.IsNullOrEmpty(version) ? null : version);
    }

    private static DateTimeOffset? ParseTimestamp(string? value) =>
        DateTimeOffset.TryParseExact(value, TimestampFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed
            : null;

    /// <summary>True for a run directory name, <c>yyyyMMddTHHmmssZ</c>.</summary>
    internal static bool IsRunId(string value) => RunIdPattern().IsMatch(value);

    [GeneratedRegex(@"^[0-9]{8}T[0-9]{6}Z\z", RegexOptions.CultureInvariant)]
    private static partial Regex RunIdPattern();

    [GeneratedRegex(@"^(?<key>[A-Z_]+)=(?<value>[\x20-\x7e]*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex MetaLinePattern();

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Reading the snapshot run failed; resolving current again")]
        public static partial void ReResolving(ILogger logger, Exception exception);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Snapshot {SnapshotId} has no usable meta file; every report reads as malformed")]
        public static partial void MetaMissing(ILogger logger, string snapshotId);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Report {Report} in snapshot {SnapshotId} is malformed ({ErrorCode}): {Reason}")]
        public static partial void ReportMalformed(ILogger logger, string report, string snapshotId, string errorCode, string reason);
    }
}
