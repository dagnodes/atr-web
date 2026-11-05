namespace ATR.WebUI.Tests;

/// <summary>A snapshot root in a fresh temporary directory, deleted on dispose. Runs are copied from the run of a
/// fixture under tests/fixtures/snapshots.</summary>
internal sealed class TemporaryRoot : IDisposable
{
    public const string FixtureRunId = "20261105T120000Z";

    public TemporaryRoot() => Directory.CreateDirectory(System.IO.Path.Combine(Path, "runs"));

    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "atr-webui-" + Guid.NewGuid());

    public void CopyRun(string fixture, string runId)
    {
        var target = Directory.CreateDirectory(System.IO.Path.Combine(Path, "runs", runId));
        foreach (var file in Directory.GetFiles(System.IO.Path.Combine(RepositoryPaths.Fixture(fixture), "runs", FixtureRunId)))
        {
            File.Copy(file, System.IO.Path.Combine(target.FullName, System.IO.Path.GetFileName(file)));
        }
    }

    public void PointCurrentAt(string runId)
    {
        // File.Move follows a link to a directory, so the swap is a delete and a create.
        var current = System.IO.Path.Combine(Path, "current");
        File.Delete(current);
        File.CreateSymbolicLink(current, "runs/" + runId);
    }

    public void DeleteRun(string runId) => Directory.Delete(System.IO.Path.Combine(Path, "runs", runId), recursive: true);

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
