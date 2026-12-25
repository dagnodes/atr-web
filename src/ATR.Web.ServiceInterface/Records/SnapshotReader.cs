using System.Diagnostics.CodeAnalysis;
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
/// Reads the captures under <c>Snapshots:Root</c>: for each report, <c>reports/&lt;report&gt;/current</c> links to its
/// latest capture, <c>reports/&lt;report&gt;/&lt;id&gt;/</c>. The directory is the one place reports come from, and
/// root writes it. Its files are not trusted for that: each is parsed strictly, and one that breaks its form yields a
/// <see cref="AtrReportVerdict.Malformed"/> report, never an exception.
/// </summary>
/// <remarks>
/// <para>A report is read alone. Its <c>current</c> is resolved once and every file is read under the capture it names,
/// so a reading describes one capture. The collector writes a capture under a name outside the id's form, renames the
/// complete directory to its id, swaps <c>current</c>, and keeps a replaced capture until an hour after the start of
/// the capture that replaced it, renaming a pruned one out of the id's form before it deletes it. A capture that
/// disappears while it is read was therefore pruned under a reader that resolved it before the swap: on an
/// <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> the reader resolves the report's
/// <c>current</c> once more, and a second failure throws <see cref="SnapshotUnavailableException"/>.</para>
/// <para>A missing <c>reports</c> directory, report directory or <c>current</c> means the report was not collected;
/// a missing or unreadable root throws <see cref="SnapshotUnavailableException"/>. The collector makes no symbolic
/// link but <c>current</c>, whose text is an id alone, so a link at any other level, a <c>current</c> that is not
/// a link, or one with another text throws <see cref="SnapshotUnavailableException"/> at once: the reader does not
/// follow a link out of the report's directory.</para>
/// <para>No file is read past a bound of its own, whatever wrote it: its length is read from the open file and
/// a longer one is not read at all, so what one reading holds in memory does not depend on the collector that
/// saved the capture. A stream past <see cref="MaxStreamBytes"/> yields a malformed report, which keeps its
/// standard error and, for a text report, its output where that stream is within the bound; a <c>meta</c> or an
/// <c>.exit</c> past its bound is one that is not in its form, and a longer <c>.cmd</c> is left out.</para>
/// </remarks>
public sealed partial class SnapshotReader(IOptions<SnapshotsOptions> options, ILogger<SnapshotReader> logger)
{
    /// <summary>The most the reader takes of a capture's standard output, and of its standard error: the bound the
    /// collector saves a stream under (<c>MAX_STREAM_BYTES</c> of <c>packaging/atr-web-collector.sh</c>, which
    /// a test compares with this).</summary>
    public const int MaxStreamBytes = 1024 * 1024;

    // The collector's own files: a few KEY=value lines, of which the version's is at most 256 characters; one
    // argument vector; a status of at most three digits and a line feed.
    private const int MaxMetaBytes = 4096;
    private const int MaxCommandBytes = 4096;
    private const int MaxExitBytes = 4;

    private const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    // The 410's text for the client, which the paging contract leaves to the list that is read.
    private const string CaptureNoLongerKept =
        "The snapshot this request reads is no longer kept; start again from the first page.";

    private readonly string _root = options.Value.Root;

    /// <summary>Called with the report's name and the attempt between resolving <c>current</c> and reading the capture,
    /// so a test can swap or prune the capture.</summary>
    internal Action<string, int>? AfterCurrentResolved { get; init; }

    /// <summary>Called with a file's name before the reader opens it in a capture, so a test can prune the capture
    /// between two of its files.</summary>
    internal Action<string>? BeforeFileRead { get; init; }

    /// <summary>Each report's latest capture, in <see cref="ReportNames.All"/> order. A report whose capture cannot be
    /// read throws <see cref="SnapshotUnavailableException"/> for the whole list.</summary>
    public async Task<IReadOnlyList<ReportReading>> ReadAllCurrentAsync(CancellationToken cancellationToken)
    {
        var readings = new List<ReportReading>(ReportNames.All.Count);
        foreach (var report in ReportNames.All)
        {
            readings.Add(await ReadCurrentAsync(report, cancellationToken).ConfigureAwait(false));
        }

        return readings;
    }

    /// <summary>The capture the report's <c>current</c> links to, or a <see cref="AtrReportVerdict.NotCollected"/>
    /// reading without one.</summary>
    public async Task<ReportReading> ReadCurrentAsync(ReportDefinition report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var id = ResolveCurrentSnapshotId(report);
                AfterCurrentResolved?.Invoke(report.Name, attempt);
                return id is null
                    ? NotCollected(report)
                    : await ReadCaptureAsync(report, id, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (attempt == 2)
                {
                    throw new SnapshotUnavailableException(exception);
                }

                Log.ReResolving(logger, report.Name, exception);
            }
        }
    }

    /// <summary>
    /// Reads the report's capture <paramref name="snapshotId"/> names, whatever <c>current</c> links to, so the pages of
    /// one cursor walk describe one capture. Only a published capture is read: one whose id sorts after
    /// <c>current</c>'s was renamed into place by a run that stopped before its swap, or is being published, and no
    /// response named it. Throws <see cref="CursorExpiredException"/> when the report holds no such published capture,
    /// or it is pruned while it is read, and <see cref="SnapshotUnavailableException"/> for any other read failure;
    /// there is no second attempt, since the capture is fixed.
    /// </summary>
    public async Task<ReportReading> ReadPinnedAsync(ReportDefinition report, string snapshotId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!SnapshotIds.IsValid(snapshotId))
        {
            throw new ArgumentException("A snapshot id is yyyyMMddTHHmmssZ.", nameof(snapshotId));
        }

        try
        {
            var current = ResolveCurrentSnapshotId(report);
            if (current is null || string.CompareOrdinal(snapshotId, current) > 0)
            {
                throw new CursorExpiredException(CaptureNoLongerKept, null);
            }

            return await ReadCaptureAsync(report, snapshotId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (IsCaptureMissing(report, snapshotId))
            {
                throw new CursorExpiredException(CaptureNoLongerKept, exception);
            }

            throw new SnapshotUnavailableException(exception);
        }
    }

    private string GetReportDirectoryPath(ReportDefinition report) => Path.Combine(_root, "reports", report.Name);

    /// <summary>Returns the id the report's <c>current</c> links to, or null when the report has none.</summary>
    private string? ResolveCurrentSnapshotId(ReportDefinition report)
    {
        if (!Directory.Exists(_root))
        {
            throw new DirectoryNotFoundException("The snapshot root does not exist.");
        }

        var reports = Path.Combine(_root, "reports");
        var directory = GetReportDirectoryPath(report);
        if (!IsDirectory(reports, "reports") || !IsDirectory(directory, "a report directory"))
        {
            return null;
        }

        var current = Path.Combine(directory, "current");
        switch (GetEntryKind(current))
        {
            case FileSystemEntryKind.Missing:
                return null;
            case FileSystemEntryKind.Link:
                var target = new FileInfo(current).LinkTarget;
                return SnapshotIds.IsValid(target)
                    ? target
                    : throw CreateInvalidLayoutException("current does not link to an id alone");
            default:
                throw CreateInvalidLayoutException("current is not a symbolic link");
        }
    }

    /// <summary>True for a directory, false for a missing entry; throws for any other entry, a link included.</summary>
    private static bool IsDirectory(string path, string what) => GetEntryKind(path) switch
    {
        FileSystemEntryKind.Directory => true,
        FileSystemEntryKind.Missing => false,
        _ => throw CreateInvalidLayoutException(what + " is not a directory"),
    };

    /// <summary>True when the capture's directory is absent under a root that is in place; false when the root is
    /// gone or the entry cannot be inspected, which is storage that fails and not a capture that was pruned.</summary>
    private bool IsCaptureMissing(ReportDefinition report, string snapshotId)
    {
        try
        {
            return Directory.Exists(_root)
                && GetEntryKind(Path.Combine(GetReportDirectoryPath(report), snapshotId)) == FileSystemEntryKind.Missing;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task<ReportReading> ReadCaptureAsync(ReportDefinition report, string id,
        CancellationToken cancellationToken)
    {
        var capture = Path.Combine(GetReportDirectoryPath(report), id);
        switch (GetEntryKind(capture))
        {
            case FileSystemEntryKind.Missing:
                throw new DirectoryNotFoundException("The capture does not exist.");
            case FileSystemEntryKind.Directory:
                break;
            default:
                throw CreateInvalidLayoutException("a capture is not a directory");
        }

        async Task<byte[]?> ReadAsync(string name, int maxBytes)
        {
            var (bytes, tooLarge) = await ReadOptionalFileAsync(capture, name, maxBytes, cancellationToken).ConfigureAwait(false);
            if (tooLarge)
            {
                Log.FileTooLarge(logger, report.Name, id, name, maxBytes);
            }

            return bytes;
        }

        if (!TryParseMeta(await ReadAsync("meta", MaxMetaBytes).ConfigureAwait(false), out var meta))
        {
            Log.MetaMissing(logger, report.Name, id);
            return new ReportReading(report, id, Verdicts.Malformed(AtrSnapshotErrorCode.MetaMissing),
                null, null, null, null, null, null, null);
        }

        var exitBytes = await ReadAsync(report.Name + ".exit", MaxExitBytes).ConfigureAwait(false);
        var (stdout, stdoutTooLarge) = await ReadOptionalFileAsync(capture, report.Name + ".stdout", MaxStreamBytes,
            cancellationToken).ConfigureAwait(false);
        var (stderr, stderrTooLarge) = await ReadOptionalFileAsync(capture, report.Name + ".stderr", MaxStreamBytes,
            cancellationToken).ConfigureAwait(false);
        var command = await ReadAsync(report.Name + ".cmd", MaxCommandBytes).ConfigureAwait(false);

        var stderrText = stderr is null || stderr.Length == 0 ? null : RecordMapping.Display(stderr);
        var commandText = command is null ? null : RecordMapping.Display(command).TrimEnd('\n');
        ReportReading CreateReading(ReportOutcome outcome, int? exitCode, IReadOnlyList<AtrRecord>? records, string? text) =>
            new(report, id, outcome, exitCode, meta.StartedAt, meta.AtrVersion, records, text, stderrText, commandText);

        if (!TryParseExit(exitBytes, out var exitCode))
        {
            Log.ReportMalformed(logger, report.Name, id, AtrSnapshotErrorCode.ExitUnreadable, "no decimal exit status");
            return CreateReading(Verdicts.Malformed(AtrSnapshotErrorCode.ExitUnreadable), null, null, null);
        }

        if (stdoutTooLarge || stderrTooLarge)
        {
            // Ahead of the timeout and of the exit's verdict: neither is a reading of a capture whose stream was
            // not read. What is within the bound is shown as for a report that timed out: the standard error, and
            // a text report's output, which is a page for a person. A records stream is not a reading here, so it
            // is neither counted nor paged.
            var reason = (stdoutTooLarge, stderrTooLarge) switch
            {
                (true, true) => $"standard output and standard error are longer than {MaxStreamBytes} bytes and were not read",
                (true, false) => $"standard output is longer than {MaxStreamBytes} bytes and was not read",
                _ => $"standard error is longer than {MaxStreamBytes} bytes and was not read",
            };
            Log.ReportMalformed(logger, report.Name, id, AtrSnapshotErrorCode.StreamTooLarge, reason);
            var within = report.Kind == AtrReportKind.Text && stdout is not null ? RecordMapping.Display(stdout) : null;
            return CreateReading(Verdicts.Malformed(AtrSnapshotErrorCode.StreamTooLarge), exitCode, null, within);
        }

        if (meta.TimeoutSeconds is not null)
        {
            // What a text report wrote until its timeout is shown; a records stream that was cut off is not a reading.
            var partial = report.Kind == AtrReportKind.Text && stdout is not null ? RecordMapping.Display(stdout) : null;
            return CreateReading(Verdicts.TimedOut, exitCode, null, partial);
        }

        if (stdout is null)
        {
            Log.ReportMalformed(logger, report.Name, id, AtrSnapshotErrorCode.StreamMalformed, "no standard output file");
            return CreateReading(Verdicts.Malformed(AtrSnapshotErrorCode.StreamMalformed), exitCode, null, null);
        }

        if (report.Kind == AtrReportKind.Text)
        {
            return CreateReading(Verdicts.ForText(exitCode), exitCode, null, RecordMapping.Display(stdout));
        }

        if (exitCode is not (0 or 4 or 5))
        {
            // Not a reading: whatever the command printed is not counted.
            return CreateReading(Verdicts.ForRecords(exitCode, []), exitCode, null, null);
        }

        List<(AtrRecord Record, RecordSeverity Severity)> rows;
        try
        {
            rows = RecordStream.Read(stdout).Select(RecordMapping.ToRecord).ToList();
        }
        catch (FormatException exception)
        {
            Log.ReportMalformed(logger, report.Name, id, AtrSnapshotErrorCode.StreamMalformed, exception.Message);
            return CreateReading(Verdicts.Malformed(AtrSnapshotErrorCode.StreamMalformed), exitCode, null, null);
        }

        var outcome = Verdicts.ForRecords(exitCode, rows.Select(row => row.Severity).ToList());
        if (outcome.Verdict == AtrReportVerdict.Malformed)
        {
            Log.ReportMalformed(logger, report.Name, id, outcome.SnapshotErrorCode!.Value, "the exit status differs from the fold");
            return CreateReading(outcome, exitCode, null, null);
        }

        return CreateReading(outcome, exitCode, rows.Select(row => row.Record).ToList(), null);
    }

    /// <summary>Returns the file's bytes; null when it does not exist in a capture that still does; and null with
    /// <c>TooLarge</c> for a file longer than <paramref name="maxBytes"/>, which is not read. A file missing
    /// because the capture itself is gone throws, so the read starts again or the pin is gone.</summary>
    private async Task<(byte[]? Bytes, bool TooLarge)> ReadOptionalFileAsync(string capture, string name, int maxBytes,
        CancellationToken cancellationToken)
    {
        BeforeFileRead?.Invoke(name);
        var path = Path.Combine(capture, name);
        switch (GetEntryKind(path))
        {
            case FileSystemEntryKind.File:
                var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                await using (stream.ConfigureAwait(false))
                {
                    // The length of the file that is open, so the array allocated from it is at most the bound.
                    var length = stream.Length;
                    if (length > maxBytes)
                    {
                        return (null, true);
                    }

                    var bytes = new byte[length];
                    await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
                    return (bytes, false);
                }

            case FileSystemEntryKind.Missing when GetEntryKind(capture) == FileSystemEntryKind.Directory:
                return (null, false);
            case FileSystemEntryKind.Missing:
                throw new DirectoryNotFoundException("The capture was removed while it was read.");
            default:
                throw CreateInvalidLayoutException(name + " is not a regular file");
        }
    }

    private enum FileSystemEntryKind
    {
        Missing,
        Directory,
        File,
        Link,
    }

    /// <summary>The kind of the entry at <paramref name="path"/>, without following a link. An entry that cannot be
    /// inspected (a directory above it that does not open) throws.</summary>
    private static FileSystemEntryKind GetEntryKind(string path)
    {
        var attributes = new FileInfo(path).Attributes;
        if ((int)attributes == -1)
        {
            return FileSystemEntryKind.Missing;
        }

        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            return FileSystemEntryKind.Link;
        }

        return attributes.HasFlag(FileAttributes.Directory) ? FileSystemEntryKind.Directory : FileSystemEntryKind.File;
    }

    private static SnapshotUnavailableException CreateInvalidLayoutException(string detail) =>
        new("The report snapshot is not in its expected form.", new InvalidDataException(detail));

    private static ReportReading NotCollected(ReportDefinition report) =>
        new(report, null, Verdicts.NotCollected, null, null, null, null, null, null, null);

    /// <summary>Reads <c>.exit</c>: a decimal status 0–255 and one line feed, nothing else. A missing file is refused as
    /// an empty one is, since a null array is an empty span.</summary>
    private static bool TryParseExit(ReadOnlySpan<byte> bytes, out int exitCode)
    {
        // No exit status, where the default would be the status of a success.
        exitCode = -1;
        if (bytes.Length is < 2 or > 4 || bytes[^1] != (byte)'\n'
            || bytes[..^1].ContainsAnyExceptInRange((byte)'0', (byte)'9'))
        {
            return false;
        }

        var value = int.Parse(bytes[..^1], NumberStyles.None, CultureInfo.InvariantCulture);
        if (value > 255)
        {
            return false;
        }

        exitCode = value;
        return true;
    }

    private sealed record CaptureMeta(DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string? AtrVersion,
        int? TimeoutSeconds);

    /// <summary>
    /// Reads <c>meta</c>: <c>KEY=value</c> lines, each ending in a line feed, keys <c>[A-Z_]+</c> appearing once, values
    /// printable ASCII. <c>STARTED_AT</c> and <c>FINISHED_AT</c> are required UTC timestamps, and
    /// <c>TIMED_OUT_AFTER</c>, where present, the timeout in whole seconds the command reached; a key this reader does
    /// not know is skipped, so the collector can add one. False for a file that breaks any of these rules.
    /// </summary>
    private static bool TryParseMeta(byte[]? bytes, [NotNullWhen(true)] out CaptureMeta? meta)
    {
        meta = null;
        if (bytes is null || bytes.Length == 0 || bytes[^1] != (byte)'\n'
            || bytes.Any(b => b != (byte)'\n' && b is < 0x20 or > 0x7e))
        {
            return false;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in Encoding.ASCII.GetString(bytes, 0, bytes.Length - 1).Split('\n'))
        {
            var match = MetaLinePattern().Match(line);
            if (!match.Success || !values.TryAdd(match.Groups["key"].Value, match.Groups["value"].Value))
            {
                return false;
            }
        }

        if (!TryParseTimestamp(values.GetValueOrDefault("STARTED_AT"), out var started)
            || !TryParseTimestamp(values.GetValueOrDefault("FINISHED_AT"), out var finished))
        {
            return false;
        }

        int? timeoutSeconds = null;
        if (values.TryGetValue("TIMED_OUT_AFTER", out var seconds))
        {
            if (!TimeoutSecondsPattern().IsMatch(seconds))
            {
                return false;
            }

            timeoutSeconds = int.Parse(seconds, NumberStyles.None, CultureInfo.InvariantCulture);
        }

        var version = values.GetValueOrDefault("AI_TOOLS_VERSION");
        meta = new CaptureMeta(started, finished, string.IsNullOrEmpty(version) ? null : version, timeoutSeconds);
        return true;
    }

    private static bool TryParseTimestamp(string? value, out DateTimeOffset timestamp) =>
        DateTimeOffset.TryParseExact(value, TimestampFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out timestamp);

    [GeneratedRegex(@"^(?<key>[A-Z_]+)=(?<value>[\x20-\x7e]*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex MetaLinePattern();

    // The collector's form for a timeout: 1 to 99999 seconds.
    [GeneratedRegex(@"^[1-9][0-9]{0,4}\z", RegexOptions.CultureInvariant)]
    private static partial Regex TimeoutSecondsPattern();

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Reading report {Report} failed; resolving its current again")]
        public static partial void ReResolving(ILogger logger, string report, Exception exception);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Report {Report} in snapshot {SnapshotId} has no usable meta file and reads as malformed")]
        public static partial void MetaMissing(ILogger logger, string report, string snapshotId);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Report {Report} in snapshot {SnapshotId}: {File} is longer than {MaxBytes} bytes and is not read")]
        public static partial void FileTooLarge(ILogger logger, string report, string snapshotId, string file, int maxBytes);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Report {Report} in snapshot {SnapshotId} is malformed ({SnapshotErrorCode}): {Reason}")]
        public static partial void ReportMalformed(ILogger logger, string report, string snapshotId,
            AtrSnapshotErrorCode snapshotErrorCode, string reason);
    }
}
