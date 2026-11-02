namespace Loum.Tests.Support;

/// <summary>The repository's files, for tests that check sources and headers.</summary>
internal static class Repository
{
    /// <summary>The folder holding Messy.slnx, found from the test's own folder.</summary>
    internal static string Root { get; } = FindRoot();

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Messy.slnx")))
                return dir.FullName;
        }

        throw new InvalidOperationException("No Messy.slnx above the test's folder.");
    }
}
