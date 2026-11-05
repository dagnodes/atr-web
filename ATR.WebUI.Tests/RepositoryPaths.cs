namespace ATR.WebUI.Tests;

/// <summary>Paths in the checkout. The fixtures hold symbolic links that a build copy would not keep, so tests read
/// them in place.</summary>
internal static class RepositoryPaths
{
    public static string Root { get; } = FindRoot();

    public static string Vectors => Path.Combine(Root, "tests", "vectors", "vectors.json");

    public static string Fixture(string name) => Path.Combine(Root, "tests", "fixtures", "snapshots", name);

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ATR.WebUI.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("ATR.WebUI.slnx was not found above " + AppContext.BaseDirectory);
    }
}
