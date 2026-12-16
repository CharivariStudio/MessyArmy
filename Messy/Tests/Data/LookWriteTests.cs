using System.Text.RegularExpressions;
using Loum.TestSupport;
using Messy.Cli;
using Messy.Game;

namespace Messy.Tests.Data;

/// <summary>
/// Messy's looks written by Loum's <c>looks</c> command (decision 504) as Write looks runs it: the committed classes,
/// service and resources are what Messy's data writes, the artist's slots kept, so data edited without its looks written
/// again fails here (CI has no Godot to run the editor's tool); every building's look has its prefab, a scene of the
/// presenter's, set as the artist sets one; and <c>check</c> lists each look's asset slots its file sets none of, the
/// units' prefabs among them until the artist sets them (decision 518).
/// </summary>
public sealed partial class LookWriteTests : IDisposable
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
        // Each committed look's asset slots its file sets none of, in its class's order: the buildings' icons, their
        // prefabs being set (#296), and the units' icons and prefabs (decision 518), each the artist's to set. Worked
        // out from the files, so a look added or a slot set changes no number here.
        var unset = Directory
            .GetFiles(Committed, "*.tres", SearchOption.AllDirectories)
            .AsValueEnumerable()
            .Select(static file => (File: file, Slots: Unset(file)))
            .Where(static look => look.Slots.Length > 0)
            .Select(static look =>
                $"  {Path.GetFileName(Path.GetDirectoryName(look.File))}.{Path.GetFileNameWithoutExtension(look.File)}: {string.Join(", ", look.Slots)}"
            )
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            $"The artist's to-do ({toDo.Length}), asset slots set neither in the data nor in the engine:",
            lines[title]
        );
        Assert.NotEmpty(unset);
        Assert.Equal(unset, toDo.AsValueEnumerable().Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(without.ReplaceLineEndings("\n").Split('\n')[^2], lines[^2]); // the counts
    }

    // A look's asset slots, by their names in the data, that its own resource sets none of: its class,
    // `script_class="X"`, is `Generated/X.cs`. A block's slots, in a sub-resource of their own, aren't read: Messy's
    // looks have no block yet.
    private static string[] Unset(string file)
    {
        var text = File.ReadAllText(file).ReplaceLineEndings("\n");
        const string Marker = "script_class=\"";
        var found = text.IndexOf(Marker, StringComparison.Ordinal);
        Assert.True(found >= 0, $"{file} names no script_class.");
        var start = found + Marker.Length;
        var own = text[text.IndexOf("\n[resource]\n", StringComparison.Ordinal)..]; // the look's, after its blocks'
        return AssetSlots(text[start..text.IndexOf('"', start)])
            .AsValueEnumerable()
            .Where(slot => !own.Contains($"\n{slot.Stored} = ", StringComparison.Ordinal))
            .Select(static slot => slot.Field)
            .ToArray();
    }

    // A generated class's asset slots, its own then its base's as an entry's class derives its section's, each by its
    // name in the data and the property its `.tres` stores, as the class declares it: a sound's its key's name.
    private static List<(string Field, string Stored)> AssetSlots(string type)
    {
        var text = File.ReadAllText(Path.Combine(Committed, "Generated", $"{type}.cs")).ReplaceLineEndings("\n");
        var slots = new List<(string, string)>();
        foreach (Match slot in AssetSlot().Matches(text))
            slots.Add((slot.Groups["field"].Value, slot.Groups["stored"].Value));
        var declared = ClassLine().Match(text);
        Assert.True(declared.Success, $"Generated/{type}.cs declares no class.");
        if (!declared.Groups["base"].Value.StartsWith("global::", StringComparison.Ordinal))
            slots.AddRange(AssetSlots(declared.Groups["base"].Value));
        return slots;
    }

    // An asset slot's property as Write looks writes it, its summary then its declaration (`/// <summary><c>icon</c>: a
    // texture, ...`, `public global::Godot.Texture2D? Icon {`), or a sound's summary naming its key's property.
    [GeneratedRegex(
        @"/// <summary><c>(?<field>[a-z0-9_]+)</c>: (?:(?:a texture|an animation|a prefab),[^\n]*\n\s*\[global::Godot\.Export\]\n\s*public global::Godot\.\w+\? (?<stored>\w+) \{|a sound, set in Godot: the key whose name <see cref=""(?<stored>\w+)""/>)"
    )]
    private static partial Regex AssetSlot();

    // A generated class's declaration, and the class it derives: `partial class UnitLook : global::Godot.Resource`.
    [GeneratedRegex(@"partial class \w+ : (?<base>[\w:.]+)")]
    private static partial Regex ClassLine();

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
