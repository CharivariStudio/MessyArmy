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
    private static readonly string Committed = Path.Combine(
        GameDataFileTests.Root,
        "MessyArmy",
        LooksTarget.Messy.Folder
    );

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
        {
            _ = Directory.CreateDirectory(Path.Combine(_project.FullName, "Messy"));
            _ = Directory.CreateSymbolicLink(Path.Combine(_project.FullName, "Messy", "Art"), art);
        }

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

    // Decision 519: Write looks runs the program from res://, a developer from the repo's root; both write into MessyArmy/.
    [Fact]
    public void The_looks_go_into_Godots_project_from_the_repo_root_as_from_the_project()
    {
        var game = Path.Combine(GameDataFileTests.Root, "MessyArmy");

        Assert.Equal(game, LooksTarget.Project(GameDataFileTests.Root));
        Assert.Equal(game, LooksTarget.Project(game));
        Assert.Equal(_project.FullName, LooksTarget.Project(_project.FullName));
    }

    [Fact]
    public void Check_lists_the_artists_to_do_of_the_committed_looks_and_still_passes()
    {
        var (code, output) = DataKit.Check(
            GameDataFileTests.Folder,
            LoumGame.Definition,
            Path.Combine(GameDataFileTests.Root, "Messy", "Art"),
            LooksTarget.ToDo("Messy/Art", Path.Combine(GameDataFileTests.Root, "MessyArmy"))
        );
        var (_, without) = DataKit.Check(
            GameDataFileTests.Folder,
            LoumGame.Definition,
            Path.Combine(GameDataFileTests.Root, "Messy", "Art")
        );

        Assert.True(code == 0, output);
        var lines = output.ReplaceLineEndings("\n").Split('\n');
        var title = Array.FindIndex(lines, l => l.StartsWith("The artist's to-do (", StringComparison.Ordinal));
        Assert.True(title > 0, output);
        var toDo = lines[(title + 1)..]
            .AsValueEnumerable()
            .TakeWhile(l => l.StartsWith("  ", StringComparison.Ordinal))
            .ToArray();
        // The buildings' prefabs are set (#296), so the to-do is the icons: each committed look whose class has an icon
        // and whose file sets none, worked out from the files so a look added or an icon set changes no number here.
        var unsetIcons = Directory
            .GetFiles(Committed, "*.tres", SearchOption.AllDirectories)
            .AsValueEnumerable()
            .Where(static file => IconUnset(file))
            .Select(file =>
                $"  {Path.GetFileName(Path.GetDirectoryName(file))}.{Path.GetFileNameWithoutExtension(file)}: icon"
            )
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            $"The artist's to-do ({toDo.Length}), asset slots set neither in the data nor in the engine:",
            lines[title]
        );
        Assert.NotEmpty(unsetIcons);
        Assert.Equal(unsetIcons, toDo.AsValueEnumerable().Order(StringComparer.Ordinal).ToArray());
        Assert.Contains("  buildings.warehouse: icon", toDo);
        Assert.Equal(without.ReplaceLineEndings("\n").Split('\n')[^2], lines[^2]); // the counts
    }

    // A look's file sets no icon while its generated class has one: `script_class="X"` names `Generated/X.cs`.
    private static bool IconUnset(string file)
    {
        var text = File.ReadAllText(file).ReplaceLineEndings("\n");
        const string Marker = "script_class=\"";
        var found = text.IndexOf(Marker, StringComparison.Ordinal);
        Assert.True(found >= 0, $"{file} names no script_class.");
        var start = found + Marker.Length;
        var name = text[start..text.IndexOf('"', start)];
        var type = File.ReadAllText(Path.Combine(Committed, "Generated", $"{name}.cs"));
        return type.Contains(" Icon ", StringComparison.Ordinal)
            && !text.Contains("\nIcon = ", StringComparison.Ordinal);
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
            Assert.Contains("[ext_resource type=\"PackedScene\" path=\"res://Art/Buildings/", file);
            Assert.DoesNotContain("\"Prefab\":", file); // the artist's, never the data's
        }
    }
}
