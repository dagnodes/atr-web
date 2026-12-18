using System.Globalization;
using System.Runtime.InteropServices;
using ATR.Web.ServiceInterface.Records;

namespace ATR.Web.Tests;

/// <summary>
/// A snapshot root in a fresh temporary directory, deleted on dispose, in the collector's layout. A capture is copied
/// from the one a fixture under tests/fixtures/snapshots publishes for the same report; it is published and pruned
/// with renames, as packaging/atr-web-collector.sh does both, so a reader sees each step whole.
/// </summary>
internal sealed partial class TemporaryRoot : IDisposable
{
    public TemporaryRoot() => Directory.CreateDirectory(System.IO.Path.Combine(Path, "reports"));

    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "atr-web-" + Guid.NewGuid());

    public string GetReportDirectoryPath(string report) => System.IO.Path.Combine(Path, "reports", report);

    public string GetCapturePath(string report, string id) => System.IO.Path.Combine(GetReportDirectoryPath(report), id);

    /// <summary>The id of the capture the fixture publishes for the report.</summary>
    public static string GetFixtureSnapshotId(string fixture, string report) =>
        new FileInfo(System.IO.Path.Combine(RepositoryPaths.Fixture(fixture), "reports", report, "current")).LinkTarget
        ?? throw new InvalidOperationException(fixture + " publishes no capture of " + report);

    /// <summary>Copies the capture the fixture publishes for the report to <paramref name="id"/>, its <c>meta</c>
    /// dated by that id, and does not publish it.</summary>
    public void CopyCapture(string fixture, string report, string id)
    {
        var source = System.IO.Path.Combine(RepositoryPaths.Fixture(fixture), "reports", report, GetFixtureSnapshotId(fixture, report));
        var target = Directory.CreateDirectory(GetCapturePath(report, id)).FullName;
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, System.IO.Path.Combine(target, System.IO.Path.GetFileName(file)));
        }

        var meta = System.IO.Path.Combine(target, "meta");
        if (File.Exists(meta))
        {
            var started = DateTimeOffset.ParseExact(id, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            var lines = File.ReadAllLines(meta).Select(line => line.Split('=', 2)[0] switch
            {
                "STARTED_AT" => "STARTED_AT=" + Timestamp(started),
                "FINISHED_AT" => "FINISHED_AT=" + Timestamp(started.AddSeconds(5)),
                _ => line,
            });
            File.WriteAllText(meta, string.Concat(lines.Select(line => line + "\n")));
        }
    }

    /// <summary>Copies and publishes each capture the fixture publishes, under the fixture's ids.</summary>
    public void CopyFixture(string fixture)
    {
        foreach (var report in ReportNames.All.Select(definition => definition.Name))
        {
            if (File.Exists(System.IO.Path.Combine(RepositoryPaths.Fixture(fixture), "reports", report, "current")))
            {
                var id = GetFixtureSnapshotId(fixture, report);
                CopyCapture(fixture, report, id);
                Publish(report, id);
            }
        }
    }

    /// <summary>Points the report's <c>current</c> at <paramref name="id"/>: a link made beside it and renamed over
    /// it, so a reader finds the earlier link or the new one.</summary>
    public void Publish(string report, string id)
    {
        var temporary = System.IO.Path.Combine(GetReportDirectoryPath(report), ".current.tmp");
        File.Delete(temporary);
        File.CreateSymbolicLink(temporary, id);
        if (Rename(temporary, System.IO.Path.Combine(GetReportDirectoryPath(report), "current")) != 0)
        {
            throw new IOException("rename failed with errno " + Marshal.GetLastPInvokeError());
        }
    }

    /// <summary>Renames the capture out of the id's form and deletes it, as the collector's prune does.</summary>
    public void Prune(string report, string id)
    {
        var retired = System.IO.Path.Combine(GetReportDirectoryPath(report), ".pruned-" + id);
        Directory.Move(GetCapturePath(report, id), retired);
        Directory.Delete(retired, recursive: true);
    }

    public void Dispose() => Directory.Delete(Path, recursive: true);

    private static string Timestamp(DateTimeOffset value) =>
        value.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    // rename(2) replaces the link that is there in one step; File.Move refuses a link that names a directory.
    [DllImport("libc", EntryPoint = "rename", SetLastError = true)]
    private static extern int Rename([MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath);
}
