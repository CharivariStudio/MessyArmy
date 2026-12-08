using Loum.Authoring;

namespace Loum.Tests.Authoring;

/// <summary>Loum's data commands, as a game's one-line program runs them (decision 93).</summary>
public sealed class DataCommandsTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("loum-check-");

    public void Dispose() => _folder.Delete(recursive: true);

    private (int Code, string Output) Run(params string[] args) => RunWith(null, args);

    private (int Code, string Output) RunWith(Func<string, ArtistToDo?>? artistToDo, params string[] args)
    {
        var output = new StringWriter();
        var code = DataCommands.Run(args, LoumGame.Definition, _folder.FullName, output, artistToDo);
        return (code, output.ToString().Replace("\r\n", "\n"));
    }

    // An artist's to-do as a game's program gives it, the folder it's asked for kept.
    private static Func<string, ArtistToDo?> ToDo(List<string> asked, params string[] notes) =>
        folder =>
        {
            asked.Add(folder);
            return new ArtistToDo(["buildings.warehouse: icon, prefab", "units.grunt: icon"], notes);
        };

    private void Write(string text) => File.WriteAllText(Path.Combine(_folder.FullName, "data.yaml"), text);

    [Fact]
    public void Check_prints_errors_with_their_place_then_the_to_dos_by_subject_then_the_counts()
    {
        Write(
            "sim: { ticks_per_second: 20 }\nfamilies:\n  types:\n    brute: { traits: { fly: {} } }\nfactions:\n  types:\n    orc: { is: brut, traits: { fly: {} } }\n"
        );

        var (code, output) = Run("check", _folder.FullName);

        Assert.Equal(1, code);
        var place = Path.Combine(_folder.FullName, "data.yaml").Replace('\\', '/');
        Assert.Equal(
            $"""
            {place}:7:16: error: `brut` isn't in `families`: did you mean `brute`?

            Not implemented yet (1), the developer's to-do:
              fly: data.yaml:4, data.yaml:7

            1 error(s), 0 warning(s), 1 not implemented yet

            """.Replace("\r\n", "\n"),
            output
        );
    }

    [Fact]
    public void Check_reports_a_list_left_open_instead_of_crashing()
    {
        Write("sim: { ticks_per_second: 20 }\nfamilies:\n  types:\n    brute: { traits: [fur,\n    orc: {}\n");

        var (code, output) = Run("check", _folder.FullName);

        Assert.Equal(1, code);
        Assert.Contains("data.yaml:4:26: error: This YAML can't be read past here", output, StringComparison.Ordinal);
        Assert.DoesNotContain("No file writes", output, StringComparison.Ordinal); // `sim:` may be in it
        Assert.Contains("1 error(s)", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_says_the_artists_to_do_after_the_developers_with_its_count()
    {
        Write("sim: { ticks_per_second: 20 }\nfamilies:\n  types:\n    brute: { traits: { fly: {} } }\n");
        var asked = new List<string>();

        var (code, output) = RunWith(ToDo(asked, "`Looks/units/grunt.tres` can't be read"), "check", _folder.FullName);

        Assert.Equal(0, code);
        Assert.Equal([_folder.FullName], asked);
        Assert.Equal(
            """

            Not implemented yet (1), the developer's to-do:
              fly: data.yaml:4

            The artist's to-do (2), asset slots set neither in the data nor in the engine:
              buildings.warehouse: icon, prefab
              units.grunt: icon
            note: `Looks/units/grunt.tres` can't be read

            0 error(s), 0 warning(s), 1 not implemented yet

            """.Replace("\r\n", "\n"),
            output
        );
    }

    [Fact]
    public void Check_without_the_artists_to_do_says_nothing_of_it()
    {
        Write("sim: { ticks_per_second: 20 }\nfamilies:\n  types:\n    brute: { traits: { fly: {} } }\n");

        var without = Run("check", _folder.FullName);
        var none = RunWith(_ => null, "check", _folder.FullName);

        Assert.DoesNotContain("artist", without.Output, StringComparison.Ordinal);
        Assert.Equal(without, none);
    }

    [Fact]
    public void Check_with_the_artists_to_do_counts_and_exits_as_without()
    {
        Write("sim: { ticks_per_second: 20 }\nfamilies:\n  types:\n    brute: { traits: { fly: {} } }\n");

        var without = Run("check", _folder.FullName);
        var with = RunWith(ToDo([]), "check", _folder.FullName);

        Assert.Contains("The artist's to-do (2)", with.Output, StringComparison.Ordinal);
        Assert.Equal(without.Code, with.Code);
        Assert.EndsWith(
            without.Output[without.Output.LastIndexOf("\n0 error", StringComparison.Ordinal)..],
            with.Output
        );
    }

    [Fact]
    public void Check_titles_the_artists_to_do_when_it_has_only_notes()
    {
        Write("sim: { ticks_per_second: 20 }\n");

        var (code, output) = RunWith(
            _ => new ArtistToDo([], ["`Looks/units/grunt.tres` can't be read"]),
            "check",
            _folder.FullName
        );

        Assert.Equal(0, code);
        Assert.Contains(
            "\nThe artist's to-do (0), asset slots set neither in the data nor in the engine:\nnote: `Looks/units/grunt.tres` can't be read\n",
            output,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Check_of_data_with_an_error_leaves_the_artists_to_do_out()
    {
        Write("sim: { ticks_per_second: 20 }\nfactions:\n  types:\n    orc: { is: brut }\n");
        var asked = new List<string>();

        var (code, output) = RunWith(ToDo(asked), "check", _folder.FullName);

        Assert.Equal(1, code);
        Assert.Empty(asked);
        Assert.DoesNotContain("artist", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_succeeds_on_data_without_errors()
    {
        Write("sim: { ticks_per_second: 20 }\n");

        Assert.Equal(0, Run("check", _folder.FullName).Code);
    }

    [Theory]
    [InlineData]
    [InlineData("check")]
    [InlineData("lint", "x")]
    [InlineData("run", "x")] // a game's own command: Loum's don't include it
    public void A_command_it_doesnt_know_prints_the_usage(params string[] args)
    {
        var (code, output) = Run(args);

        Assert.Equal(1, code);
        Assert.StartsWith("usage:", output);
    }

    [Fact]
    public void Load_prints_each_error_and_their_count_and_gives_no_data()
    {
        Write(
            "sim: { ticks_per_second: 20 }\nfamilies:\n  types:\n    brute: { traits: {} }\nfactions:\n  types:\n    orc: { is: brut, traits: {} }\n"
        );
        var output = new StringWriter();

        var data = DataCommands.Load(_folder.FullName, LoumGame.Definition, _folder.FullName, output);

        Assert.Null(data);
        var place = Path.Combine(_folder.FullName, "data.yaml").Replace('\\', '/');
        Assert.Equal(
            $"{place}:7:16: error: `brut` isn't in `families`: did you mean `brute`?\n1 error(s): `check` lists them all.\n",
            output.ToString().Replace("\r\n", "\n")
        );
    }

    [Fact]
    public void Load_gives_the_data_without_errors()
    {
        Write("sim: { ticks_per_second: 20 }\n");
        var output = new StringWriter();

        Assert.NotNull(DataCommands.Load(_folder.FullName, LoumGame.Definition, _folder.FullName, output));
        Assert.Empty(output.ToString());
    }

    [Fact]
    public void Load_refuses_a_missing_folder()
    {
        var output = new StringWriter();

        Assert.Null(
            DataCommands.Load(Path.Combine(_folder.FullName, "none"), LoumGame.Definition, _folder.FullName, output)
        );
        Assert.EndsWith("none` isn't a folder.", output.ToString().TrimEnd());
    }

    [Fact]
    public void The_usage_lists_the_games_own_commands_after_Loums()
    {
        var output = new StringWriter();

        DataCommands.Run(
            ["lint"],
            LoumGame.Definition,
            _folder.FullName,
            output,
            artistToDo: null,
            "run <data folder>",
            "show <x>"
        );

        Assert.EndsWith(" | run <data folder> | show <x>", output.ToString().TrimEnd());
    }

    [Fact]
    public void Traits_prints_an_entrys_tree_with_each_lines_source()
    {
        Write(
            "sim: { ticks_per_second: 20 }\nfamilies:\n  types:\n    brute: { traits: { mobile: { speed: 2 } } }\nfactions:\n  types:\n    orc: { is: brute, traits: {} }\n"
                + "units:\n  types:\n    grunt: { is: orc, traits: { include: [ quick ] } }\n"
                + "traits:\n  look_schema: { name: text }\n  types:\n    quick: { look: { name: Quick }, mobile: { speed: 5 } }\n"
        );

        var (code, output) = Run("traits", _folder.FullName, "units.grunt");

        Assert.Equal(0, code);
        Assert.Equal(
            [
                "units.grunt",
                "  quick                                                  included",
                "    mobile.speed: 5                                      quick",
                "  mobile.speed: 2                                        brute (families), replaced",
            ],
            output.TrimEnd().Split('\n')
        );
    }

    [Fact]
    public void Traits_moves_the_sources_past_a_line_longer_than_their_column()
    {
        Write(
            "sim: { ticks_per_second: 20 }\nfamilies:\n  types:\n    brute: { traits: {} }\nfactions:\n  types:\n    orc: { is: brute, traits: {} }\n"
                + "units:\n  types:\n    grunt: { is: orc, traits: { mobile: { speed: 2 }, moods: { calm_beyond_measure: { start: 50, decay: { amount: 0.25, every: 10s } } } } }\n"
        );

        var (code, output) = Run("traits", _folder.FullName, "units.grunt");

        Assert.Equal(0, code);
        var lines = output.TrimEnd().Split('\n');
        Assert.Equal("  moods.calm_beyond_measure.decay: 0.25 % every 10 s (0.025 %/s) own", lines[3]);
        Assert.Equal(
            lines[2].LastIndexOf(" own", StringComparison.Ordinal),
            lines[1].LastIndexOf(" own", StringComparison.Ordinal)
        ); // the others lined up
    }

    [Theory]
    [InlineData("units.nobody")]
    [InlineData("grunt")]
    [InlineData(".grunt")]
    public void Traits_of_no_entry_says_how_to_name_one(string entry)
    {
        Write("sim: { ticks_per_second: 20 }\n");

        var (code, output) = Run("traits", _folder.FullName, entry);

        Assert.Equal(1, code);
        Assert.Equal($"`{entry}` isn't an entry of the data: write `section.key`, as `units.grunt`.\n", output);
    }

    [Fact]
    public void Traits_of_data_with_errors_lists_them_and_stops()
    {
        Write("sim: { ticks_per_second: 0 }\n");

        var (code, output) = Run("traits", _folder.FullName, "units.grunt");

        Assert.Equal(1, code);
        Assert.EndsWith("error(s): `check` lists them all.\n", output);
    }

    [Fact]
    public void Check_of_a_missing_folder_is_refused()
    {
        var (code, output) = Run("check", Path.Combine(_folder.FullName, "none"));

        Assert.Equal(1, code);
        Assert.Contains("isn't a folder", output);
    }

    [Fact]
    public void Bake_writes_the_content_as_csharp_and_rewrites_it_only_when_it_changes()
    {
        Write("sim: { ticks_per_second: 20 }\nfamilies:\n  types:\n    brute: { traits: {} }\n");
        var file = Path.Combine(_folder.FullName, "out", "Content.g.cs");

        var (code, output) = Run("bake", _folder.FullName, file, "Game.Baked");
        var written = File.GetLastWriteTimeUtc(file);
        File.SetLastWriteTimeUtc(file, written.AddHours(-1));
        Run("bake", _folder.FullName, file, "Game.Baked");

        Assert.Equal(0, code);
        Assert.EndsWith($"Baked {_folder.FullName} into {file}.\n", output);
        Assert.Contains("namespace @Game.@Baked", File.ReadAllText(file));
        Assert.Equal(written.AddHours(-1), File.GetLastWriteTimeUtc(file)); // the same code: left as it was
    }

    [Fact]
    public void Bake_rewrites_the_file_when_the_content_changes()
    {
        var file = Path.Combine(_folder.FullName, "Content.g.cs");
        Write("sim: { ticks_per_second: 20 }\n");
        Run("bake", _folder.FullName, file, "Game.Baked");

        Write("sim: { ticks_per_second: 30 }\n");
        Run("bake", _folder.FullName, file, "Game.Baked");

        Assert.Contains("TicksPerSecond = 30L", File.ReadAllText(file));
    }

    [Fact]
    public void Bake_says_why_it_doesnt_bake_rather_than_crash()
    {
        Write("sim: { ticks_per_second: 20 }\n");

        var (code, output) = Run("bake", _folder.FullName, Path.Combine(_folder.FullName, "out.cs"), "Not A Namespace");

        Assert.Equal(1, code);
        Assert.StartsWith(
            "bake: error LOUMDATA: Not baked: `Not A Namespace` isn't a namespace",
            output.Split('\n')[^2]
        );
    }

    [Fact]
    public void Bake_refuses_data_with_errors_and_writes_nothing()
    {
        Write("sim: { ticks_per_second: 20 }\nfactions:\n  types:\n    orc: { is: brut, traits: {} }\n");
        var file = Path.Combine(_folder.FullName, "Content.g.cs");

        var (code, output) = Run("bake", _folder.FullName, file, "Game.Baked");

        Assert.Equal(1, code);
        Assert.Contains("Not baked: the data has 1 error(s).", output);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Bake_prints_each_error_for_MSBuild_and_only_counts_the_to_dos()
    {
        Write(
            "sim: { ticks_per_second: 20 }\nfamilies:\n  types:\n    brute: { traits: { fly: {} } }\nfactions:\n  types:\n    orc: { is: brut, traits: {} }\n"
        );

        var (code, output) = Run(
            "bake",
            _folder.FullName,
            Path.Combine(_folder.FullName, "Content.g.cs"),
            "Game.Baked"
        );

        Assert.Equal(1, code);
        var path = Path.Combine(_folder.FullName, "data.yaml");
        Assert.Equal(
            $"""
            {path}(7,16,7,20): error LOUMDATA: `brut` isn't in `families`: did you mean `brute`?
            1 not implemented yet: `check` lists them.
            Not baked: the data has 1 error(s).

            """.Replace("\r\n", "\n"),
            output
        );
    }

    [Fact]
    public void Bake_refuses_an_entry_whose_handle_cant_be_named_at_its_key_and_writes_nothing()
    {
        Write(
            "sim: { ticks_per_second: 20 }\nfamilies:\n  types:\n    brute: { traits: {} }\nfactions:\n  types:\n    orc: { is: brute, traits: {} }\n    factions: { is: brute, traits: {} }\n"
        );
        var file = Path.Combine(_folder.FullName, "Content.g.cs");

        var (code, output) = Run("bake", _folder.FullName, file, "Game.Baked");

        Assert.Equal(1, code);
        var path = Path.Combine(_folder.FullName, "data.yaml");
        Assert.Equal(
            $"""
            {path}(8,5,8,13): error LOUMDATA: `factions.factions` can't have a handle: it would be named `Factions.Factions`, its own class's name. Rename the entry.
            Not baked: the data has 1 error(s).

            """.Replace("\r\n", "\n"),
            output
        );
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Bake_keeps_each_message_on_one_line()
    {
        Write(
            "sim: { ticks_per_second: 20 }\nfactions:\n  types:\n    orc: { is: \"no\\nwarning: here\", traits: {} }\n"
        );

        var (_, output) = Run("bake", _folder.FullName, Path.Combine(_folder.FullName, "Content.g.cs"), "Game.Baked");

        var line = Assert.Single(output.Split('\n'), l => l.Contains("LOUMDATA", StringComparison.Ordinal));
        Assert.Contains("no\\nwarning: here", line);
    }

    [Fact]
    public void Bake_of_a_missing_folder_is_an_error_MSBuild_reads()
    {
        var (code, output) = Run(
            "bake",
            Path.Combine(_folder.FullName, "none"),
            Path.Combine(_folder.FullName, "out.cs"),
            "Game.Baked"
        );

        Assert.Equal(1, code);
        Assert.StartsWith("bake: error LOUMDATA: ", output);
    }

    [Fact]
    public void Bake_writes_a_warning_as_an_MSBuild_warning()
    {
        var warning = new Diagnostic(Severity.Warning, "worth a look", new SourceRange("a.yaml", 2, 3, 2, 5));

        Assert.Equal(
            $"{Path.Combine(_folder.FullName, "a.yaml")}(2,3,2,5): warning LOUMDATA: worth a look",
            DataCommands.BuildLine(_folder.FullName, warning)
        );
    }
}
