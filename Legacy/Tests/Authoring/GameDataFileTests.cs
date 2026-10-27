using Messy.Authoring;

namespace Messy.Tests.Authoring;

/// <summary>The real Messy/Data/GD.yaml must always pass the check.</summary>
public class GameDataFileTests
{
    public static string GdYamlPath => Path.Combine(RepoRoot(), "..", "Messy", "Data", "GD.yaml");

    [Fact]
    public void Core_GD_yaml_has_no_errors()
    {
        var result = Checker.Check(File.ReadAllText(GdYamlPath));
        Assert.False(result.Diagnostics.HasErrors, string.Join("\n", result.Diagnostics.Errors));
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Messy.sln")))
                return dir.FullName;
        throw new InvalidOperationException("Messy.sln not found above the test output folder");
    }
}
