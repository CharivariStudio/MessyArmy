using Loum.TestSupport;
using Messy.Cli;
using Messy.Game;

namespace Messy.Tests.Data;

/// <summary>
/// Messy's looks written by Loum's <c>looks</c> command (decision 504) as Write looks runs it: the committed classes,
/// service and resources are what Messy's data writes, the artist's slots kept, so data edited without its looks written
/// again fails here (CI has no Godot to run the editor's tool); and every building's look has its prefab, a scene of the
/// presenter's, set as the artist sets one.
/// </summary>
public sealed class LookWriteTests : IDisposable
{
    private static readonly string Committed = Path.Combine(GameDataFileTests.Root, LooksTarget.Messy.Folder);

    private readonly DirectoryInfo _project = Directory.CreateTempSubdirectory("messy-looks-");

    public void Dispose() => _project.Delete(recursive: true);

    // Every file of a folder, by its path from it, `/` between names.
    private static Dictionary<string, string> Files(string folder)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            files.Add(Path.GetRelativePath(folder, file).Replace('\\', '/'), File.ReadAllText(file));
        return files;
    }

    [Fact]
    public void The_committed_looks_are_what_the_data_writes()
    {
        var copy = Path.Combine(_project.FullName, LooksTarget.Messy.Folder);
        foreach (var (file, text) in Files(Committed))
        {
            var path = Path.Combine(copy, file);
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!); // !: a file's folder
            File.WriteAllText(path, text);
        }
        var art = Path.Combine(GameDataFileTests.Root, "Messy", "Art");
        if (Directory.Exists(art)) // the data's asset paths are files under it (decision 102)
            _ = Directory.CreateSymbolicLink(Path.Combine(_project.FullName, "Messy", "Art"), art);

        var (code, output) = LookKit.Write(
            GameDataFileTests.Folder,
            LoumGame.Definition,
            "Messy/Art",
            LooksTarget.Messy,
            _project.FullName
        );

        Assert.True(code == 0, output);
        Assert.DoesNotContain(": written", output, StringComparison.Ordinal);
        Assert.DoesNotContain(": removed", output, StringComparison.Ordinal);
        Assert.Equal(Files(Committed), Files(copy));
    }

    [Fact]
    public void Every_buildings_look_has_a_prefab_its_artist_set()
    {
        var data = GameDataFileTests.Data;
        var buildings = data.Ids<BuildingEntry>().ToArray();

        Assert.NotEmpty(buildings);
        foreach (var building in buildings)
        {
            var file = File.ReadAllText(Path.Combine(Committed, "buildings", $"{data.Key(building)}.tres"));
            Assert.Contains("Prefab = ExtResource(\"", file);
            Assert.Contains("[ext_resource type=\"PackedScene\" path=\"res://Messy/Presenter/Art/Buildings/", file);
            Assert.DoesNotContain("\"Prefab\":", file); // the artist's, never the data's
        }
    }
}
