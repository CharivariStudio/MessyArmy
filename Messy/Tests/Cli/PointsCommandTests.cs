using System.Text.RegularExpressions;
using Loum.Authoring;
using Messy.Cli;
using Messy.Game;
using Messy.Tests.Data;

namespace Messy.Tests.Cli;

/// <summary>
/// <c>points</c> (#213): a copy of the data whose units have no body, for JPSW's runs on the real data (decisions 433
/// and 474). It drops the <c>bodies:</c> section and every <c>body</c> key whatever their layout, and refuses a copy
/// that isn't the data but for its bodies.
/// </summary>
public sealed partial class PointsCommandTests : IDisposable
{
    private static readonly string Assets = Path.Combine(GameDataFileTests.Root, "Messy", "Art");

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("messy-points-test-");

    public void Dispose() => _folder.Delete(recursive: true);

    private string Copy => Path.Combine(_folder.FullName, "copy");

    private static (int Code, string Output) Run(params string[] args)
    {
        var output = new StringWriter();
        var code = PointsCommand.Run(args, Assets, output);
        return (code, output.ToString());
    }

    private static GameData Loaded(string folder)
    {
        var load = GameData.LoadFolder(folder, LoumGame.Definition, Assets);
        Assert.True(load.Data is not null, string.Join("\n", load.Diagnostics));
        return load.Data;
    }

    [GeneratedRegex(@"^\s*bodies\s*:|[{,\s]body\s*:", RegexOptions.Multiline)]
    private static partial Regex BodyKey();

    [Fact]
    public void The_copy_of_the_real_data_has_no_body_and_is_the_data_but_for_its_bodies()
    {
        var (code, output) = Run(GameDataFileTests.Folder, Copy);

        Assert.True(code == 0, output);
        Assert.Contains("4 `body` key(s) and 1 `bodies:` section(s) dropped", output, StringComparison.Ordinal);
        foreach (var file in Directory.GetFiles(Copy, "*.yaml", SearchOption.AllDirectories))
            Assert.DoesNotMatch(BodyKey(), File.ReadAllText(file));
        var copy = GameData.LoadFolder(Copy, LoumGame.Definition, Assets);
        Assert.Equal(0, copy.Diagnostics.AsValueEnumerable().Count(static d => d.Severity == Severity.Error));
        Assert.Equal(["1 kind of movement for routes: walk (point)."], copy.Notes);
        // Every entry and value of the data, but for the bodies' lines, which the data has.
        var data = GameDataFileTests.Data.Dump();
        Assert.NotEqual(data, PointsCommand.Unbodied(data));
        Assert.Equal(PointsCommand.Unbodied(data), copy.Data!.Dump()); // !: no error, so it loaded
    }

    // The real units.yaml with the goblin's and the orc's `mobile` written another way, and the bodies too: each layout
    // the copy must drop them from, the data then the same but for its bodies. Keys of a block map at a line's start
    // and of flow maps, as Messy's data writes them (PointsCommand.WithoutBodies).
    public static TheoryData<string, string, string> Layouts =>
        new()
        {
            {
                "block, a comment beside",
                "mobile:\n          body: small   # its body\n          speed: 2.5",
                "mobile:\n          speed: 1.5\n          body: large"
            },
            {
                "block, the value under its key",
                "mobile:\n          body:\n            small\n          speed: 2.5",
                "mobile:\n          speed: 1.5\n          body:\n            # its body\n            large"
            },
            {
                "flow over lines",
                "mobile: {\n            body: small,\n            speed: 2.5 }",
                "mobile: {\n            speed: 1.5,\n            body: large\n          }"
            },
            {
                "flow, the body first then last",
                "mobile: { body: small, speed: 2.5 }",
                "mobile: {speed: 1.5,body: large}"
            },
            {
                "flow, quoted values and text",
                "mobile: { body: \"small\", speed: 2.5 }   # a { body: x, } comment",
                "mobile: { speed: 1.5, body: 'large' }"
            },
        };

    [Theory]
    [MemberData(nameof(Layouts))]
    public void The_copy_drops_the_bodies_whatever_their_layout(string layout, string goblin, string orc)
    {
        const string Orc =
            "      is: orc\n      traits:\n        destructible: { health: 200, defense: 20 }\n        combatant: { stats: { attack: { start: 15 } } }\n        ";
        var folder = GameDataFileTests.EditedFolder(
            "units.yaml",
            text =>
            {
                text = Replaced(text, "mobile: { speed: 2.5, body: small }\n", goblin + "\n");
                text = Replaced(text, Orc + "mobile: { speed: 1.5, body: large }", Orc + orc);
                text = Replaced(
                    text,
                    "    small: { radius: 0.2 }",
                    "    # a comment in the section\n# one at its start\n    small:\n      radius: 0.2 # skeleton, goblin\n\n"
                );
                return Replaced(
                    text,
                    "        name: Goblin\n        description: \"\"",
                    "        name: Goblin\n        description: \"a { body: small }, body: large\""
                );
            }
        );
        try
        {
            var data = Loaded(folder.FullName);
            Assert.Equal(2, MessyTerrains.Of(data).Kinds); // the edit kept the bodies, laid out its way

            var (code, output) = Run(folder.FullName, Copy);

            Assert.True(code == 0, $"{layout}: {output}");
            var copy = Loaded(Copy);
            Assert.Equal(1, MessyTerrains.Of(copy).Kinds);
            Assert.Equal(PointsCommand.Unbodied(data.Dump()), copy.Dump());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // `text` with `from` replaced by `to`, which it must hold: a data edit that moved it fails here, not by testing less.
    private static string Replaced(string text, string from, string to)
    {
        Assert.Contains(from, text, StringComparison.Ordinal);
        return text.Replace(from, to, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("mobile: { speed: 2.5, body: small }", "mobile: { speed: 2.5 }")]
    [InlineData("mobile: { body: small, speed: 2.5 }", "mobile: { speed: 2.5 }")]
    [InlineData("mobile: { speed: 2.5, body: small, moves: walk }", "mobile: { speed: 2.5, moves: walk }")]
    [InlineData("mobile: { body: small }", "mobile: { }")]
    [InlineData("mobile: { speed: 2.5 , body : small }  # body: small", "mobile: { speed: 2.5 }  # body: small")]
    [InlineData("look: { name: \"x, body: y\" }", "look: { name: \"x, body: y\" }")]
    [InlineData("look: { name: somebody: 1 }", "look: { name: somebody: 1 }")]
    [InlineData("  bodyguard: 1", "  bodyguard: 1")]
    [InlineData("a:\n  body: small\n  speed: 2.5\r", "a:\n  speed: 2.5\r")]
    [InlineData("a:\r\n  body: small\r\n  speed: 2.5\r\n", "a:\r\n  speed: 2.5\r\n")]
    [InlineData("units:\nbodies:\n  types:\n\n    small: { radius: 0.2 }\n# next\nmap:", "units:\n# next\nmap:")]
    [InlineData("bodies: { types: { small: { radius: 0.2 } } }\nmap:", "map:")]
    [InlineData("  bodies:\n    x: 1", "  bodies:\n    x: 1")]
    [InlineData("a:\n  body: # c\n    radius: 3\n  speed: 2.5", "a:\n  speed: 2.5")]
    [InlineData("a:\n  body: \t\n    radius: 3\n  speed: 2.5", "a:\n  speed: 2.5")]
    [InlineData("bodies:\n  types:\n# c\n    small: 1\nmap:", "map:")]
    [InlineData("bodies:\n- small\n- large\nmap:", "map:")]
    [InlineData("a:\n  description: one, body: two\n  speed: 1", "a:\n  description: one, body: two\n  speed: 1")]
    [InlineData("a:\n  body: small, big\n  x: 1", "a:\n  x: 1")]
    [InlineData("m: {\n  speed: 1, body: small\n}\nn: x, body: y", "m: {\n  speed: 1\n}\nn: x, body: y")]
    [InlineData("m: [ { body: small }, {speed: 1,body: [a, b]} ]", "m: [ { }, {speed: 1} ]")]
    public void A_file_loses_its_body_keys_and_bodies_section_and_nothing_else(string text, string expected)
    {
        Assert.Equal(expected, PointsCommand.WithoutBodies(text).Text);
    }

    [Fact]
    public void A_file_without_bodies_is_copied_as_it_is()
    {
        var text = GameDataFileTests.Text("map.yaml");

        Assert.Equal((text, 0, 0), PointsCommand.WithoutBodies(text));
    }

    [Fact]
    public void A_copy_over_a_former_one_leaves_none_of_its_files()
    {
        Assert.Equal(0, Run(GameDataFileTests.Folder, Copy).Code);
        var stale = Path.Combine(Copy, "Generated", "old.yaml");
        File.WriteAllText(stale, "bodies:\n  types: { small: { radius: 0.2 } }\n");

        var (code, output) = Run(GameDataFileTests.Folder, Copy);

        Assert.True(code == 0, output);
        Assert.False(File.Exists(stale));
    }

    [Fact]
    public void A_copy_over_a_former_one_never_deletes_through_a_linked_folder()
    {
        // A folder linked into a former copy keeps its own files: the stale ones are the copy's, never a link's.
        if (OperatingSystem.IsWindows())
            return; // a symbolic link there needs a privilege a test runner may lack: Linux's CI runs it
        Assert.Equal(0, Run(GameDataFileTests.Folder, Copy).Code);
        var outside = Directory.CreateDirectory(Path.Combine(_folder.FullName, "outside"));
        var theirs = Path.Combine(outside.FullName, "theirs.yaml");
        File.WriteAllText(theirs, "# theirs: a comment, so the copy still loads through the link\n");
        _ = Directory.CreateSymbolicLink(Path.Combine(Copy, "linked"), outside.FullName);

        var (code, output) = Run(GameDataFileTests.Folder, Copy);

        Assert.True(code == 0, output);
        Assert.True(File.Exists(theirs));
    }

    [Fact]
    public void A_folder_holding_files_that_isnt_a_former_copy_is_refused_and_kept()
    {
        // A mistyped folder never loses its own files: only one marked a copy is written over.
        var mine = Path.Combine(Copy, "mine.yaml");
        _ = Directory.CreateDirectory(Copy);
        File.WriteAllText(mine, "map: {}\n");

        var (code, output) = Run(GameDataFileTests.Folder, Copy);

        Assert.Equal(1, code);
        Assert.Contains($"it holds files and no `{PointsCommand.Marker}`", output, StringComparison.Ordinal);
        Assert.Equal("map: {}\n", File.ReadAllText(mine));
        Assert.Single(Directory.GetFiles(Copy, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("one")]
    [InlineData("one", "two", "three")]
    public void A_command_line_without_two_folders_is_refused(params string[] args)
    {
        Assert.Equal((1, PointsCommand.Usage + Environment.NewLine), Run(args));
    }

    [Fact]
    public void A_data_folder_that_isnt_one_is_refused()
    {
        var missing = Path.Combine(_folder.FullName, "missing");

        var (code, output) = Run(missing, Copy);

        Assert.Equal(1, code);
        Assert.Contains($"`{missing}` isn't a folder", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_copy_into_the_data_or_round_it_is_refused()
    {
        var inside = Path.Combine(GameDataFileTests.Folder, "points");

        Assert.Equal(1, Run(GameDataFileTests.Folder, inside).Code);
        Assert.Equal(1, Run(GameDataFileTests.Folder, GameDataFileTests.Folder).Code);
        Assert.Equal(1, Run(GameDataFileTests.Folder, Path.GetDirectoryName(GameDataFileTests.Folder)!).Code); // !: a folder in the repo
        Assert.False(Directory.Exists(inside));
    }

    [Fact]
    public void Data_that_doesnt_load_is_refused()
    {
        // A radius past half a tile, which `check` refuses (decision 474), and the copy would drop.
        var folder = GameDataFileTests.EditedFolder(
            "units.yaml",
            static text => text.Replace("small: { radius: 0.2 }", "small: { radius: 0.7 }", StringComparison.Ordinal)
        );
        try
        {
            var (code, output) = Run(folder.FullName, Copy);

            Assert.Equal(1, code);
            Assert.Contains("doesn't load: run `check", output, StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
