using Messy.Cli;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Tests.Data;
using Messy.Tests.Game;

namespace Messy.Tests.Cli;

/// <summary><c>run</c> (decision 157): the real data's start, headless, with each need's average every few ticks.</summary>
public sealed class RunCommandTests
{
    private static readonly string Assets = Path.Combine(GameDataFileTests.Root, "Messy", "Art");

    private static (int Code, string[] Lines) Run(params string[] args)
    {
        var output = new StringWriter();
        var code = RunCommand.Run(args, Assets, output);
        string[] lines = output.ToString().Replace("\r\n", "\n").TrimEnd().Split('\n');
        // The Profile build's note on Tracy (decision 369), its own test's: the tables read as in any build.
        return (
            code,
            [.. lines.AsValueEnumerable().Where(static l => !l.StartsWith(TracyNote, StringComparison.Ordinal))]
        );
    }

    private const string TracyNote = "Profiling with Tracy on 127.0.0.1";

    [Fact]
    public void A_run_saves_at_the_tick_it_was_told_and_goes_on()
    {
        var folder = Directory.CreateTempSubdirectory("messy-save-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.sav");

            var (code, lines) = Run(
                GameDataFileTests.Folder,
                "--factions",
                "goblin,orc",
                "--ticks",
                "60",
                "--every",
                "60",
                "--save-at",
                "20",
                path
            );

            Assert.Equal(0, code);
            Assert.Contains($"Saved tick 20 to {path}.", lines);
            Assert.Contains(lines, static line => line.TrimStart().StartsWith("60 ", StringComparison.Ordinal)); // and it went on
            var info = Loum.Core.SaveInfo.Read(path);
            Assert.Null(info.Refusal);
            Assert.Equal(20, info.Tick);
            Assert.Contains(info.Builds, static b => b.Assembly == "Messy.Game");
            using var dump = new StringWriter();
            Assert.Equal(0, Loum.Core.SaveCommand.Run(["dump", path], dump, TextWriter.Null));
            Assert.Contains("tick 20", dump.ToString(), StringComparison.Ordinal);
            // Decision 406: the census watches, so the save holds no stream or reader of it.
            Assert.DoesNotContain("Census", dump.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_run_stopped_before_its_save_says_so_and_fails()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var output = new StringWriter();
        var path = Path.Combine(Path.GetTempPath(), "messy-never-saved.sav");

        var code = RunCommand.Run(
            [GameDataFileTests.Folder, "--factions", "goblin,orc", "--ticks", "60", "--save-at", "20", path],
            Assets,
            output,
            stop.Token
        );

        Assert.Equal(1, code);
        Assert.Contains(
            $"Stopped before tick 20: nothing saved to {path}.",
            output.ToString(),
            StringComparison.Ordinal
        );
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void A_save_that_cant_be_written_says_why_and_fails()
    {
        var path = Path.Combine(Path.GetTempPath(), "messy-no-such-folder", "a.sav");

        var (code, lines) = Run(
            GameDataFileTests.Folder,
            "--factions",
            "goblin,orc",
            "--ticks",
            "2",
            "--save-at",
            "1",
            path
        );

        Assert.Equal(1, code);
        Assert.Contains(lines, line => line.StartsWith($"Couldn't save to {path}: ", StringComparison.Ordinal));
    }

    // A whole run, the save at its first step, as what takes it says: nothing on a command line makes a capture fail.
    private static (int Code, string Output) RunSaving(string path, Func<Loum.Core.SaveData> capture)
    {
        var output = new StringWriter();
        var code = RunCommand.Run(
            [GameDataFileTests.Folder, "--factions", "goblin,orc", "--ticks", "1", "--save-at", "0", path],
            Assets,
            output,
            capture,
            default
        );
        return (code, output.ToString());
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(Loum.Interop.LoumNativeException))]
    [InlineData(typeof(InsufficientMemoryException))]
    [InlineData(typeof(OutOfMemoryException))]
    [InlineData(typeof(OverflowException))]
    public void What_taking_or_writing_a_save_fails_with_is_said_rather_than_thrown(Type kind)
    {
        var failure = (Exception)Activator.CreateInstance(kind, "what went wrong")!; // !: each takes a message
        Assert.True(RunCommand.IsSaveFailure(failure));

        var (code, output) = RunSaving("a.sav", () => throw failure);

        Assert.Equal(1, code);
        Assert.Contains($"Couldn't save to a.sav: {failure.Message}", output, StringComparison.Ordinal);
    }

    [Fact]
    public void What_isnt_a_save_failing_is_thrown_as_the_bug_it_is()
    {
        Assert.False(RunCommand.IsSaveFailure(new ArgumentException()));
        Assert.Throws<ArgumentException>(() => RunSaving("a.sav", static () => throw new ArgumentException("a bug")));
    }

    [Fact]
    public void A_capture_refused_says_why_and_starts_no_write()
    {
        var path = Path.Combine(Path.GetTempPath(), $"messy-refused-{Guid.NewGuid():N}.sav");

        var (code, output) = RunSaving(path, static () => throw new InvalidOperationException("a row with no name"));

        Assert.Equal(1, code);
        Assert.Contains($"Couldn't save to {path}: a row with no name", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Saved tick", output, StringComparison.Ordinal);
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData("--save-at", "5")] // no file
    [InlineData("--save-at", "many", "a.sav")]
    [InlineData("--save-at", "5", "")] // no path
    [InlineData("--ticks", "4", "--save-at", "5", "a.sav")] // a tick the run doesn't reach
    public void A_save_at_that_cant_be_is_refused_with_the_usage(params string[] rest)
    {
        var (code, lines) = Run([GameDataFileTests.Folder, .. rest]);

        Assert.Equal(1, code);
        Assert.Equal(RunCommand.Usage, Assert.Single(lines));
    }

    [Fact]
    public void A_profile_build_says_how_to_watch_the_run_in_tracy()
    {
        var output = new StringWriter();

        Assert.Equal(0, RunCommand.Run([GameDataFileTests.Folder, "--ticks", "0"], Assets, output));
#if LOUM_PROFILE
        Assert.Contains($"{TracyNote}: open its viewer first", output.ToString(), StringComparison.Ordinal);
#else
        Assert.DoesNotContain(TracyNote, output.ToString(), StringComparison.Ordinal);
#endif
    }

    // A row of the table, its cells by the header's names: fixed widths, as the command writes them
    // (10 for the tick and the units, each stat as wide as its name and one space, right-aligned;
    // then each gauge's, `hunger.value zones`, and each watched average's, left-aligned, 2 spaces
    // before each, a name holding one space at most: `skeleton happiness.value`).
    private static Dictionary<string, string> Row(string[] lines, long tick)
    {
        var header = lines
            .AsValueEnumerable()
            .First(static l => l.TrimStart().StartsWith("tick", StringComparison.Ordinal));
        // The right-aligned columns end where the first gauge's name starts: each ends with its name,
        // and starts where the one before ends.
        var zones = header.IndexOf(" zones", StringComparison.Ordinal);
        if (zones < 0)
        {
            throw new InvalidOperationException(
                "The header has no gauge column: the parser looks for the first `... zones` one."
            );
        }
        var wide = header.LastIndexOf("  ", zones, StringComparison.Ordinal);
        var columns = new List<(string Name, int Start, int Width)>();
        var end = 0;
        while (end < wide)
        {
            var start = end;
            while (end < wide && header[end] == ' ')
                end++;
            while (end < wide && header[end] != ' ')
                end++;
            columns.Add((header[start..end].Trim(), start, end - start));
        }
        var narrow = end; // where the left-aligned columns start
        // Each wide column starts 2 after the one before ends, at its name: as wide as the next start allows.
        var names = header[narrow..]
            .Split("  ", StringSplitOptions.RemoveEmptyEntries)
            .AsValueEnumerable()
            .Select(static n => n.Trim())
            .Where(static n => n.Length > 0)
            .ToArray();
        var starts = new int[names.Length + 1];
        var from = narrow;
        for (var i = 0; i < names.Length; i++)
            from = starts[i] = header.IndexOf("  " + names[i], from, StringComparison.Ordinal) + 2;
        starts[^1] = int.MaxValue / 2;
        for (var i = 0; i < names.Length; i++)
            columns.Add((names[i], starts[i], starts[i + 1] - 2 - starts[i]));

        var label = tick.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var line in lines)
        {
            if (line.Length >= 10 && line[..10].Trim() == label)
            {
                return columns.AsValueEnumerable().ToDictionary(static c => c.Name, c => Cell(line, c.Start, c.Width));
            }
        }

        throw new InvalidOperationException($"No row for tick {tick}.");
    }

    private static string Cell(string line, int start, int width) =>
        start >= line.Length ? "" : line.Substring(start, Math.Min(width, line.Length - start)).Trim();

    [Fact]
    public void A_run_prints_each_needs_average_every_few_ticks_and_after_the_last()
    {
        var (code, lines) = Run(
            GameDataFileTests.Folder,
            "--factions",
            "goblin,orc",
            "--ticks",
            "450",
            "--every",
            "200"
        );

        Assert.Equal(0, code);
        Assert.StartsWith("4 faction(s) in the data, picked: goblin, orc; seed 1, 20 ticks a second", lines[0]);
        Assert.Equal(
            ["0", "200", "400", "450"],
            lines
                .AsValueEnumerable()
                .Skip(2)
                .Select(static l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0])
                .ToArray()
        );
        // Hygiene loses 1 every 10 s, exactly over each period whatever a unit's phase: 200 ticks.
        Assert.Equal("100.0", Row(lines, 0)["hygiene.value"]);
        Assert.Equal("99.0", Row(lines, 200)["hygiene.value"]);
        Assert.Equal("98.0", Row(lines, 400)["hygiene.value"]);
        Assert.Equal("6", Row(lines, 0)["units"]);
    }

    [Fact]
    public void Without_factions_it_picks_the_datas_first_ones()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "0");

        Assert.Equal(0, code);
        Assert.Equal("4 faction(s) in the data, picked: goblin, orc; seed 1, 20 ticks a second", lines[0]); // the data's first two
        Assert.Equal(3, lines.Length); // the line above, the header, tick 0
    }

    [Fact]
    public void A_faction_the_data_hasnt_is_refused_with_the_ones_it_has()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--factions", "goblin,elf");

        Assert.Equal(1, code);
        Assert.StartsWith("`elf` isn't a faction of the data: ", lines[0]);
        Assert.Contains("goblin", lines[0]);
    }

    [Fact]
    public void The_wrong_number_of_factions_says_how_many_to_pick()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--factions", "goblin");

        Assert.Equal(1, code);
        Assert.Equal(["Pick 2 factions (`start.factions`): 1 is picked."], lines);
    }

    [Fact]
    public void The_picks_are_listed_in_the_datas_order_whatever_the_command_lines()
    {
        var (_, lines) = Run(GameDataFileTests.Folder, "--factions", "orc,goblin", "--ticks", "0");

        Assert.StartsWith("4 faction(s) in the data, picked: goblin, orc;", lines[0]);
    }

    [Fact]
    public void A_faction_picked_twice_is_refused()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--factions", "goblin, goblin");

        Assert.Equal(1, code);
        Assert.Equal(["`goblin` is picked twice."], lines);
    }

    [Fact]
    public void An_empty_name_between_commas_is_no_faction()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--factions", "goblin,,orc,", "--ticks", "0");

        Assert.Equal(0, code);
        Assert.StartsWith("4 faction(s) in the data, picked: goblin, orc;", lines[0]);
    }

    [Fact]
    public void Events_prints_each_effect_a_hook_applied_with_its_amount()
    {
        // Decision 251: the famine scar, on each goblin starting starving (hunger 10).
        var folder = Directory.CreateTempSubdirectory("messy-run-");
        try
        {
            const string Hunger =
                "        include: [hunger, sleep, heat]\n        hunger: { stats: { value: { decay: { amount: 0.5, every: 5s } } } }\n        sleep: { stats: { value: { decay: { amount: 0.5, every: 5s } } } }\n        joy:";
            var text = GameDataFileTests.Text("units.yaml");
            Assert.Contains(Hunger, text, StringComparison.Ordinal);
            text = text.Replace(
                Hunger,
                Hunger.Replace(
                    "hunger: { stats: { value: { decay:",
                    "hunger: { stats: { value: { start: 10, decay:",
                    StringComparison.Ordinal
                ),
                StringComparison.Ordinal
            );
            GameDataFileTests.WriteData(folder.FullName, ("units.yaml", text));

            var (code, lines) = Run(folder.FullName, "--factions", "goblin,skeleton", "--ticks", "2", "--events");

            Assert.Equal(0, code);
            string[] scars =
            [
                .. lines.AsValueEnumerable().Where(static l => l.Contains("add: { stat:", StringComparison.Ordinal)),
            ];
            Assert.Equal(
                [
                    "  tick 1  unit 1  add: { stat: happiness.value, amount: -10 }  -10",
                    "  tick 1  unit 2  add: { stat: happiness.value, amount: -10 }  -10",
                    "  tick 1  unit 3  add: { stat: happiness.value, amount: -10 }  -10",
                ],
                scars
            );
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Unit_lists_the_famine_scar_with_its_source_and_stacks()
    {
        // Decision 352: the goblins start starving, each scarred on its first tick.
        var folder = Directory.CreateTempSubdirectory("messy-run-");
        try
        {
            const string Hunger =
                "        hunger: { stats: { value: { decay: { amount: 0.5, every: 5s } } } }\n        sleep:";
            var text = GameDataFileTests.Text("units.yaml");
            Assert.Contains(Hunger, text, StringComparison.Ordinal);
            text = text.Replace(
                Hunger,
                Hunger.Replace("value: { decay:", "value: { start: 10, decay:", StringComparison.Ordinal),
                StringComparison.Ordinal
            );
            GameDataFileTests.WriteData(folder.FullName, ("units.yaml", text));

            var (code, lines) = Run(folder.FullName, "--factions", "goblin,skeleton", "--ticks", "2", "--unit", "1");

            Assert.Equal(0, code);
            Assert.Contains(
                lines,
                static l =>
                    l.TrimStart().StartsWith("famine_scar ", StringComparison.Ordinal)
                    && l.EndsWith("on_enter_starving ×1", StringComparison.Ordinal)
            );
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Events_prints_a_traits_effect_as_written_with_no_amount()
    {
        // Decision 251: the goblins start furious, so their faction riots on its first tick.
        var folder = Directory.CreateTempSubdirectory("messy-run-");
        try
        {
            const string Needs = "        include: [hunger, sleep, heat]\n        hunger:";
            var text = GameDataFileTests.Text("units.yaml");
            Assert.Contains(Needs, text, StringComparison.Ordinal);
            text = text.Replace(
                Needs,
                "        include: [hunger, sleep, heat]\n        happiness: { stats: { value: { start: 5 } } }\n        hunger:",
                StringComparison.Ordinal
            );
            GameDataFileTests.WriteData(folder.FullName, ("units.yaml", text));

            var (code, lines) = Run(folder.FullName, "--factions", "goblin,skeleton", "--ticks", "2", "--events");

            Assert.Equal(0, code);
            Assert.Contains("  tick 1  factions.goblin  add: { traits: [riot] }", lines);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_types_own_stat_is_never_counted_among_its_units()
    {
        // Decision 334: `pride`, new, nothing else touching it: each goblin's own at 70, and the
        // skeleton faction's own at 10, its companion carrying a stat's columns and its zone. The
        // table counts the three goblins alone.
        var folder = Directory.CreateTempSubdirectory("messy-run-");
        try
        {
            const string Shared =
                "      shared:                        # the faction's own side, one for all its skeletons (decisions 271 and 287)\n";
            const string Hunger = "    hunger:\n      look: { name: Hunger";
            const string Goblin = "        mobile: { speed: 2.5, body: small }\n        include: [hunger, sleep, heat]";
            var units = GameDataFileTests.Text("units.yaml");
            var traits = GameDataFileTests.Text("traits.yaml");
            foreach (var place in new[] { Shared, Goblin })
                Assert.Contains(place, units, StringComparison.Ordinal);
            Assert.Contains(Hunger, traits, StringComparison.Ordinal);
            units = units
                .Replace(
                    Shared,
                    Shared + "        include: [ pride ]\n        pride: { stats: { value: { start: 10 } } }\n",
                    StringComparison.Ordinal
                )
                .Replace(
                    Goblin,
                    "        mobile: { speed: 2.5, body: small }\n        include: [hunger, sleep, heat, pride]",
                    StringComparison.Ordinal
                );
            traits = traits.Replace(
                Hunger,
                "    pride: { look: { name: Pride, description: \"\" }, stats: { value: { start: 70, max: 100, zones: { meek: { from: 0, look: { name: Meek, description: \"\" } }, proud: { from: 50, look: { name: Proud, description: \"\" } } } } } }\n"
                    + Hunger,
                StringComparison.Ordinal
            );
            GameDataFileTests.WriteData(folder.FullName, ("units.yaml", units), ("traits.yaml", traits));

            var (code, lines) = Run(folder.FullName, "--factions", "goblin,skeleton", "--ticks", "20", "--every", "20");

            Assert.Equal(0, code);
            Assert.Equal("70.0", Row(lines, 20)["pride.value"]);
            Assert.Equal("proud 3", Row(lines, 20)["pride.value zones"]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_need_no_picked_unit_has_shows_a_dash()
    {
        // Goblins' heat swapped for chill: of goblins and skeletons, no unit has heat (orcs and trolls do).
        var folder = Directory.CreateTempSubdirectory("messy-run-");
        try
        {
            var units = GameDataFileTests
                .Text("units.yaml")
                .Replace(
                    "mobile: { speed: 2.5, body: small }\n        include: [hunger, sleep, heat]",
                    "mobile: { speed: 2.5, body: small }\n        include: [hunger, sleep, chill]",
                    StringComparison.Ordinal
                )
                .Replace(
                    "heat: { stats: { value: { decay: { amount: 0.5, every: 10s } } } }     # TODO: rate",
                    "chill: { stats: { value: { start: 50 } } }",
                    StringComparison.Ordinal
                );
            var traits = GameDataFileTests
                .Text("traits.yaml")
                .Replace(
                    "    hunger:\n      look: { name: Hunger",
                    "    chill: { look: { name: Chill, description: \"\" }, stats: { value: { start: 0, max: 100 } } }\n    hunger:\n      look: { name: Hunger",
                    StringComparison.Ordinal
                );
            GameDataFileTests.WriteData(folder.FullName, ("units.yaml", units), ("traits.yaml", traits));

            var (code, lines) = Run(folder.FullName, "--factions", "goblin,skeleton", "--ticks", "0");

            Assert.Equal(0, code);
            Assert.Equal("-", Row(lines, 0)["heat.value"]);
            Assert.Equal("50.0", Row(lines, 0)["chill.value"]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_run_says_how_many_warnings_left_something_out_and_runs_without_it()
    {
        // Decision 281: in a dev run, what doesn't bind is left out, said at start.
        var folder = Directory.CreateTempSubdirectory("messy-run-");
        try
        {
            var text = GameDataFileTests
                .Text("traits.yaml")
                .Replace(
                    "      modifiers: [ { stat: happiness.value, flat: 5 } ]          # TODO: value",
                    "      modifiers: [ { stat: happiness.vlaue, flat: 5 } ]",
                    StringComparison.Ordinal
                );
            GameDataFileTests.WriteData(folder.FullName, ("traits.yaml", text));

            var (code, lines) = Run(folder.FullName, "--factions", "goblin,orc", "--ticks", "0");

            Assert.Equal(0, code);
            Assert.Contains(
                lines,
                static l =>
                    l.EndsWith(
                        "did you mean `happiness.value`? This modifier is left out (decision 281).",
                        StringComparison.Ordinal
                    )
            );
            Assert.Contains("1 warning(s): what each names is left out of this run (decision 281).", lines);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Events_print_none_when_a_linked_stat_goes_with_its_trait()
    {
        // Orcs start furious, so brutes gain berserk and its rage (decisions 299 and 305); a tick
        // later their other needs' zones lift their happiness out of furious, and berserk goes.
        var folder = Directory.CreateTempSubdirectory("messy-run-");
        try
        {
            var text = GameDataFileTests
                .Text("units.yaml")
                .Replace(
                    "        combatant: { stats: { attack: { start: 15 } } }\n        mobile: { speed: 1.5, body: large }\n        include: [hunger, sleep, heat]\n",
                    "        combatant: { stats: { attack: { start: 15 } } }\n        mobile: { speed: 1.5, body: large }\n        include: [hunger, sleep, heat]\n        happiness: { stats: { value: { start: 4 } } }\n",
                    StringComparison.Ordinal
                );
            GameDataFileTests.WriteData(folder.FullName, ("units.yaml", text));

            var (code, lines) = Run(folder.FullName, "--factions", "goblin,orc", "--ticks", "5", "--events");

            Assert.Equal(0, code);
            Assert.Contains("  tick 2  unit 4  berserk.rage  none → raging", lines);
            Assert.Contains("  tick 3  unit 4  berserk.rage  raging → none", lines); // decision 282
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData]
    [InlineData("--ticks", "5")]
    [InlineData("folder", "--ticks")]
    [InlineData("folder", "--ticks", "-1")]
    [InlineData("folder", "--ticks", "x")]
    [InlineData("folder", "--every", "0")]
    [InlineData("folder", "--seed", "-3")]
    [InlineData("folder", "--speed", "2")]
    [InlineData("folder", "--factions", "--ticks", "5")] // an option where a value goes
    [InlineData("folder", "--ticks", "9223372036854775807")] // one step more wouldn't fit
    [InlineData("folder", "--unit", "0")] // units are numbered from 1
    [InlineData("folder", "--unit", "x")]
    [InlineData("folder", "--threads", "0")] // 1 is the fewest: the sim's thread alone
    [InlineData("folder", "--threads", "65")] // past RunCommand.Options.MaxThreads
    [InlineData("folder", "--threads", "x")]
    [InlineData("folder", "--path-workers", "-1")] // 0 is the fewest: searches on the sim's thread
    [InlineData("folder", "--path-workers", "64")] // past the sim's most, a grid's searches less its own thread
    [InlineData("folder", "--path-workers", "x")]
    [InlineData("folder", "--search", "astar")] // mosaic or jpsw
    [InlineData("folder", "--search", "Mosaic")]
    [InlineData("folder", "--search")]
    public void A_command_line_it_cant_read_prints_the_usage(params string[] args)
    {
        var (code, lines) = Run(args);

        Assert.Equal(1, code);
        Assert.Equal([RunCommand.Usage], lines);
    }

    [Fact]
    public void Data_with_errors_doesnt_run()
    {
        var folder = Directory.CreateTempSubdirectory("messy-run-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "data.yaml"), "sim: { ticks_per_second: 0 }\n");

            var (code, lines) = Run(folder.FullName);

            Assert.Equal(1, code);
            Assert.EndsWith("error(s): `check` lists them all.", lines[^1]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_folder_that_doesnt_exist_doesnt_run()
    {
        var (code, lines) = Run(Path.Combine(GameDataFileTests.Folder, "none"));

        Assert.Equal(1, code);
        Assert.EndsWith("none` isn't a folder.", lines[0]);
    }

    [Fact]
    public void Each_gauge_shows_its_units_per_zone_none_before_the_first_tick()
    {
        var (code, lines) = Run(
            GameDataFileTests.Folder,
            "--factions",
            "goblin,orc",
            "--ticks",
            "200",
            "--every",
            "200"
        );

        Assert.Equal(0, code);
        Assert.Equal("none 6", Row(lines, 0)["hunger.value zones"]); // no unit placed yet (decision 161)
        Assert.Equal("fed 6", Row(lines, 200)["hunger.value zones"]); // every hunger still above 50
    }

    [Fact]
    public void A_watched_average_shows_its_value_and_zone_or_no_units()
    {
        // Every family averages happiness, its factions with it (decision 310): the picked factions'
        // and their families' averages are shown, and a template asked for with --template.
        var (code, lines) = Run(
            GameDataFileTests.Folder,
            "--factions",
            "goblin,skeleton",
            "--ticks",
            "200",
            "--every",
            "200"
        );
        var (_, unpicked) = Run(
            GameDataFileTests.Folder,
            "--factions",
            "goblin,orc",
            "--ticks",
            "200",
            "--every",
            "200",
            "--template",
            "factions.skeleton"
        );
        var (_, unasked) = Run(
            GameDataFileTests.Folder,
            "--factions",
            "goblin,orc",
            "--ticks",
            "200",
            "--every",
            "200"
        );

        Assert.Equal(0, code);
        Assert.Equal("no units", Row(lines, 0)["skeleton happiness.value"]); // before its first tick
        Assert.Equal("100.0 happy", Row(lines, 200)["skeleton happiness.value"]);
        Assert.Equal("no units", Row(unpicked, 200)["skeleton happiness.value"]); // decision 239: no skeleton spawned
        Assert.False(Row(unasked, 200).ContainsKey("skeleton happiness.value")); // neither picked nor asked for
        Assert.True(Row(unasked, 200).ContainsKey("orc happiness.value"));
    }

    [Fact]
    public void An_averages_column_keeps_its_section_only_when_two_would_read_the_same()
    {
        var names = RunCommand.Census.ColumnNames([
            ("factions.skeleton", "happiness.value"),
            ("units.skeleton", "happiness.value"), // `scope: type` beside `scope: faction`
            ("factions.goblin", "happiness.value"),
        ]);

        Assert.Equal(
            ["factions.skeleton happiness.value", "units.skeleton happiness.value", "goblin happiness.value"],
            names
        );
    }

    [Fact]
    public void Template_lists_a_templates_traits_then_its_averages_zone()
    {
        var (code, lines) = Run(
            GameDataFileTests.Folder,
            "--factions",
            "goblin,skeleton",
            "--ticks",
            "200",
            "--template",
            "factions.skeleton"
        );

        Assert.Equal(0, code);
        var at = Array.IndexOf(lines, "factions.skeleton, after tick 200:");
        Assert.True(at >= 0);
        // Decision 287: the skeletons' `fear` is the faction's own `while`, in its `shared` block.
        Assert.Matches(@"^  while: when \{ has: furious \} +shared$", lines[at + 1]);
        Assert.Matches(@"^  happy +average of happiness\.value, 100 over 3 unit\(s\)$", lines[^1]);
    }

    [Theory]
    [InlineData("factions.nope")]
    [InlineData("traits.happiness")] // an entry with no companion (decision 244)
    public void Template_naming_no_template_is_refused(string template)
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "1", "--template", template);

        Assert.Equal(1, code);
        Assert.Contains(
            $"`{template}` isn't a unit type, faction or family: write `section.key`, as `factions.skeleton`.",
            lines
        );
    }

    [Fact]
    public void Events_prints_each_templates_zone_change()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--factions", "goblin,skeleton", "--ticks", "2", "--events");

        Assert.Equal(0, code);
        Assert.Contains("  tick 1  factions.skeleton  happiness.value  none → happy", lines);
    }

    [Fact]
    public void Events_prints_each_zone_change_with_its_tick()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--factions", "goblin,orc", "--ticks", "2", "--events");

        Assert.Equal(0, code);
        Assert.Contains("  tick 1  unit 1  hunger.value  none → fed", lines);
        Assert.Contains("  tick 1  factions.orc  happiness.value  none → neutral", lines);
        Assert.Equal(
            6 * 6 + 4,
            lines.AsValueEnumerable().Count(static l => l.StartsWith("  tick 1  ", StringComparison.Ordinal))
        ); // 6 units, 6 gauges; goblin's, orc's and their families' happiness
    }

    [Fact]
    public void Without_events_no_change_is_printed()
    {
        var (_, lines) = Run(GameDataFileTests.Folder, "--factions", "goblin,orc", "--ticks", "2");

        Assert.DoesNotContain(lines, static l => l.StartsWith("  tick ", StringComparison.Ordinal));
    }

    [Fact]
    public void Unit_prints_that_units_traits_after_the_last_tick_its_zones_among_them()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--factions", "goblin,orc", "--ticks", "2", "--unit", "1");

        Assert.Equal(0, code);
        var at = Array.IndexOf(lines, "unit 1, after tick 2:");
        Assert.True(at > 0);
        Assert.Contains(
            lines[at..],
            static l =>
                l.TrimStart().StartsWith("fed ", StringComparison.Ordinal)
                && l.EndsWith("zone of hunger.value", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void Unit_lists_the_sim_the_last_row_shows()
    {
        // After tick 0 no unit is in a zone yet (decision 161): the row says none, and so does the list.
        var (code, lines) = Run(GameDataFileTests.Folder, "--factions", "goblin,orc", "--ticks", "0", "--unit", "1");

        Assert.Equal(0, code);
        Assert.Equal("none 6", Row(lines, 0)["hunger.value zones"]);
        Assert.Contains("unit 1, after tick 0:", lines);
        Assert.DoesNotContain(lines, static l => l.EndsWith("zone of hunger.value", StringComparison.Ordinal));
    }

    [Fact]
    public void A_unit_the_start_doesnt_spawn_is_refused()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--factions", "goblin,orc", "--unit", "7");

        Assert.Equal(1, code);
        Assert.Contains("There's no unit 7: the start spawns units 1 to 6.", lines);
    }

    [Fact]
    public void Threads_change_no_line_of_a_run()
    {
        // Decision 182: a thread count changes how fast a pass runs, never what it computes.
        var one = Run(GameDataFileTests.Folder, "--ticks", "300", "--every", "50", "--events", "--threads", "1");
        var four = Run(GameDataFileTests.Folder, "--ticks", "300", "--every", "50", "--events", "--threads", "4");

        Assert.Equal(0, one.Code);
        Assert.Equal(one.Lines, four.Lines);
    }

    [Fact]
    public void Threads_are_read()
    {
        Assert.Equal(4, RunCommand.Options.Parse(["folder", "--threads", "4"])!.Threads); // !: a command line it reads
        Assert.Null(RunCommand.Options.Parse(["folder"])!.Threads);
    }

    [Fact]
    public void The_explorer_takes_its_port_or_flecs_own()
    {
        // Decision 357: `--explorer`, `--explorer <port>`; a port outside 1 to 65535 is the usage.
        Assert.Null(RunCommand.Options.Parse(["folder"])!.Explorer); // !: command lines it reads
        Assert.Equal(27_750, RunCommand.Options.Parse(["folder", "--explorer"])!.Explorer);
        Assert.Equal(27_751, RunCommand.Options.Parse(["folder", "--explorer", "27751"])!.Explorer);
        var flags = RunCommand.Options.Parse(["folder", "--explorer", "--events"])!;
        Assert.Equal((27_750, true), (flags.Explorer, flags.Events));
        Assert.Null(RunCommand.Options.Parse(["folder", "--explorer", "0"]));
        Assert.Null(RunCommand.Options.Parse(["folder", "--explorer", "65536"]));
        Assert.Null(RunCommand.Options.Parse(["folder", "--explorer", "port"]));
        // Decision 372: Flecs' statistics' clock, the wall's unless sim time is asked, with the Explorer only.
        Assert.Null(RunCommand.Options.Parse(["folder", "--explorer"])!.StatsClock);
        Assert.Equal(
            Loum.Core.ExplorerClock.Sim,
            RunCommand.Options.Parse(["folder", "--explorer", "--stats-clock", "sim"])!.StatsClock
        );
        Assert.Equal(
            Loum.Core.ExplorerClock.Wall,
            RunCommand.Options.Parse(["folder", "--explorer", "27751", "--stats-clock", "wall"])!.StatsClock
        );
        Assert.Null(RunCommand.Options.Parse(["folder", "--stats-clock", "sim"])); // a clock serves nothing alone
        Assert.Null(RunCommand.Options.Parse(["folder", "--explorer", "--stats-clock", "game"]));
    }

    [Fact]
    public void A_run_serving_the_explorer_stops_when_asked()
    {
        // Decision 357: stopped before its first tick, it said where to look; a release build has none.
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        int port,
            code;
        StringWriter output;
        var attempt = 0;
        do // a port FreePort freed may be taken before the run takes it: another one then
        {
            port = FreePort();
            output = new StringWriter();
            code = RunCommand.Run(
                [GameDataFileTests.Folder, "--ticks", "5", "--explorer", $"{port}", "--stats-clock", "sim"],
                Assets,
                output,
                stop.Token
            );
        } while (++attempt < 5 && output.ToString().Contains($"Port {port} can't", StringComparison.Ordinal));

#if LOUM_NAMES && LOUM_EXPLORER
        Assert.Equal(0, code);
        Assert.Contains(
            $"Serving the Flecs Explorer on 127.0.0.1:{port}, read-only, its statistics on sim time",
            output.ToString(),
            StringComparison.Ordinal
        );
#else
        Assert.Equal(1, code);
        Assert.Contains("No Explorer: The Explorer is a dev build's", output.ToString(), StringComparison.Ordinal);
#endif
    }

    // ---------- --load (decision 383)

    // A folder of its own for the test's saves, deleted after.
    private static void InFolder(Action<string> test)
    {
        var folder = Directory.CreateTempSubdirectory("messy-load-");
        try
        {
            test(folder.FullName);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // `points`' copy of the real data written into `folder`, its units points, for a run under JPSW, which refuses a
    // body (decisions 433 and 474, #213): the copy's folder.
    private static string Points(string folder)
    {
        var points = Path.Combine(folder, "points");
        _ = PointsCommand.Write(GameDataFileTests.Folder, points);
        return points;
    }

    [Fact]
    public void A_run_loaded_from_a_save_goes_on_as_the_run_that_saved_it()
    {
        InFolder(static folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            var (_, whole) = Run(GameDataFileTests.Folder, "--ticks", "60", "--every", "20", "--events");
            var (saved, _) = Run(GameDataFileTests.Folder, "--ticks", "20", "--save-at", "20", path);
            Assert.Equal(0, saved);

            var (code, lines) = Run(
                GameDataFileTests.Folder,
                "--load",
                path,
                "--ticks",
                "40",
                "--every",
                "20",
                "--events"
            );

            Assert.Equal(0, code);
            Assert.Equal($"Loaded {path} at tick 20: seed 1, 20 ticks a second", lines[0]);
            // The table from the save's tick on, with its events, the columns and rows of the run that never stopped.
            Assert.Equal(whole[1], lines[1]);
            var at = Array.FindIndex(whole, static l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0] == "20");
            Assert.Equal(whole[at..], lines[2..]);
        });
    }

    [Fact]
    public void A_loaded_run_saves_at_the_tick_it_reaches_and_shows_a_unit_after_its_last()
    {
        InFolder(static folder =>
        {
            var (a, b) = (Path.Combine(folder, "a.sav"), Path.Combine(folder, "b.sav"));
            Run(GameDataFileTests.Folder, "--ticks", "10", "--save-at", "10", a);

            var (code, lines) = Run(
                GameDataFileTests.Folder,
                "--load",
                a,
                "--ticks",
                "5",
                "--save-at",
                "5",
                b,
                "--unit",
                "2",
                "--template",
                "factions.orc"
            );

            Assert.Equal(0, code);
            Assert.Contains($"Saved tick 15 to {b}.", lines);
            Assert.Contains("unit 2, after tick 15:", lines);
            Assert.Contains("factions.orc, after tick 15:", lines);
            Assert.Equal(15, Loum.Core.SaveInfo.Read(b).Tick);
        });
    }

    [Theory]
    [InlineData("--seed", "2")]
    [InlineData("--factions", "goblin,orc")]
    public void A_seed_or_factions_with_a_load_are_refused_as_the_saves(string option, string value)
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--load", "a.sav", option, value);

        Assert.Equal(1, code);
        Assert.Equal(
            "With --load, the seed and the factions are the save's: leave out --seed and --factions.",
            Assert.Single(lines)
        );
    }

    // ---------- --dev and --watch (decisions 396 and 422)

    // The data with the skeleton unit renamed: a template gone, one new, before a release (decision 396).
    private static string SkeletonRenamed(string text) =>
        text.Replace("recruits: { skeleton: 3 }", "recruits: { bones: 3 }", StringComparison.Ordinal)
            .Replace(
                "    skeleton:\n      look:\n        name: Skeleton\n        description: \"\"\n      is: skeleton",
                "    bones:\n      look:\n        name: Skeleton\n        description: \"\"\n      is: skeleton",
                StringComparison.Ordinal
            );

    // The data with a trait added: an edit a tolerant load takes.
    private static string TraitAdded(string text) =>
        text.Replace(
            "    cheerful:",
            "    reloaded: { look: { name: R, description: \"\" } }\n    cheerful:",
            StringComparison.Ordinal
        );

    // A save at tick 20 of the data as it is, and a folder of it edited, the test given both; the folders deleted after.
    private static void SavedThenEdited(string file, Func<string, string> edit, Action<string, string> test)
    {
        InFolder(folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            var (saved, _) = Run(
                GameDataFileTests.Folder,
                "--factions",
                "skeleton,goblin",
                "--ticks",
                "20",
                "--save-at",
                "20",
                path
            );
            Assert.Equal(0, saved);
            var edited = GameDataFileTests.EditedFolder(file, edit);
            try
            {
                test(path, edited.FullName);
            }
            finally
            {
                edited.Delete(recursive: true);
            }
        });
    }

    [Fact]
    public void A_load_across_a_data_edit_is_tolerant_and_prints_its_report()
    {
        SavedThenEdited(
            "traits.yaml",
            TraitAdded,
            static (path, edited) =>
            {
                var (code, lines) = Run(edited, "--load", path, "--ticks", "5", "--every", "5");

                Assert.Equal(0, code);
                Assert.Contains("  new bit traits.reloaded", lines);
                Assert.Contains(lines, static line => line.TrimStart().StartsWith("25 ", StringComparison.Ordinal));
            }
        );
    }

    [Fact]
    public void A_load_without_dev_refuses_a_template_gone_naming_it()
    {
        SavedThenEdited(
            "units.yaml",
            SkeletonRenamed,
            static (path, edited) =>
            {
                var (code, lines) = Run(edited, "--load", path, "--ticks", "5");

                Assert.Equal(1, code);
                Assert.Equal($"Couldn't load {path}: refused, TemplateRemoved (units.skeleton).", lines[^1]);
            }
        );
    }

    [Fact]
    public void A_load_with_dev_drops_a_gone_templates_units_with_a_warning()
    {
        SavedThenEdited(
            "units.yaml",
            SkeletonRenamed,
            static (path, edited) =>
            {
                var (code, lines) = Run(edited, "--load", path, "--dev", "--ticks", "5", "--every", "5");

#if LOUM_NAMES
                Assert.Equal(0, code);
                Assert.Contains("  warning: units.skeleton is gone from the data: its 3 unit(s) removed", lines);
                Assert.Equal("3", Row(lines, 25)["units"]); // the goblins alone
#else
                Assert.Equal(1, code);
                Assert.Equal(RunCommand.Usage, Assert.Single(lines)); // a release build has no --dev
#endif
            }
        );
    }

    [Fact]
    public void A_dev_without_a_load_is_refused_with_the_usage()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--dev", "--ticks", "1");

        Assert.Equal(1, code);
        Assert.Equal(RunCommand.Usage, Assert.Single(lines));
    }

    // A watched run of the folder at the data's 20 ticks a second, on a thread of its own, so the test edits the data
    // while it runs; stopped as Ctrl+C stops it once a line starting with `outcome` is written, then a row of the
    // table after it, then `RunOn` more for a second reload to show: its exit code and lines once done. Never a fixed
    // number of ticks, which a loaded machine's watcher may come after (#150, seen on Windows): the run goes on
    // until each, or a minute for each; and stopped whatever fails, never left running on a folder deleted.
    private static (int Code, string[] Lines) WatchedRun(string folder, Action<string> edits, string outcome)
    {
        using var stop = new CancellationTokenSource();
        using var watching = new ManualResetEventSlim();
        using var ranOn = new ManualResetEventSlim();
        var output = new Cued("Watching ", watching.Set) { Outcome = outcome, OnRowAfterOutcome = ranOn.Set };
        var run = Task.Run(() =>
            RunCommand.Run([folder, "--watch", "--ticks", "100000", "--every", "20"], Assets, output, stop.Token)
        );
        try
        {
            AwaitWatching(watching, run);
            edits(Path.Combine(folder, "traits.yaml"));
            AwaitWatching(ranOn, run, "No reload's outcome and a row after it in 60 s.");
            stop.CancelAfter(RunOn);
        }
        catch
        {
            StopBeforeTheFolderGoes(stop, run);
            throw;
        }
        var code = run.GetAwaiter().GetResult();
        return (code, output.ToString().Replace("\r\n", "\n").TrimEnd().Split('\n'));
    }

    // How long a watched run goes on after the row that follows its reload's outcome: five times the watch's settle
    // delay, for a second reload to show.
    private static readonly TimeSpan RunOn = DataWatch.Settle * 5;

    // A watched run a test failed beside, stopped as Ctrl+C stops it and given a few seconds to end before its caller
    // deletes the folder: on Windows the watcher still open on it can make the delete fail, its error hiding the
    // test's. What the run itself ends with is left unread, the failure that brought us here being the one to show.
    private static void StopBeforeTheFolderGoes(CancellationTokenSource stop, Task<int> run)
    {
        stop.Cancel();
        _ = SpinWait.SpinUntil(() => run.IsCompleted, TimeSpan.FromSeconds(5));
    }

    // A row of the table, by its shape rather than its first character: the tick then the units, each a whole number
    // right-aligned in 10 columns, as the command writes them.
    private static bool IsRow(string line) =>
        line.Length >= 20 && IsWholeCell(line.AsSpan(0, 10)) && IsWholeCell(line.AsSpan(10, 10));

    // A cell holding a whole number right-aligned: spaces, then digits to its end.
    private static bool IsWholeCell(ReadOnlySpan<char> cell)
    {
        var digits = cell.TrimStart(' ');
        return !digits.IsEmpty && !digits.ContainsAnyExceptInRange('0', '9');
    }

#if LOUM_NAMES
    // True when a row of the table follows the line starting with `outcome`: the run ticked on after it.
    private static bool RanOnAfter(string[] lines, string outcome)
    {
        var at = Array.FindIndex(lines, line => line.StartsWith(outcome, StringComparison.Ordinal));
        return at >= 0 && lines.AsValueEnumerable().Skip(at + 1).Any(IsRow);
    }
#endif

    // The run watching its folder, said on its output: an edit before that would go unseen (a slow build, under
    // coverage say, takes its time starting). A run that ends first (a release build's, refusing --watch with the
    // usage) is left to the test's own assertions.
    private static void AwaitWatching(
        ManualResetEventSlim watching,
        Task<int> run,
        string failure = "No watch in 60 s."
    )
    {
        for (var waited = 0; waited < 60_000; waited += 50)
        {
            if (watching.Wait(50) || run.IsCompleted)
                return;
        }
        Assert.Fail(failure);
    }

    // A writer that calls `cue`'s action as a line starting with it is written, on the run's thread.
    private sealed class Cued(string cue, Action action) : StringWriter
    {
        /// <summary>Called as a reload's first line, <c>... changed: reloading</c>, is written; null for nothing.</summary>
        public Action? OnReloading { get; init; }

        /// <summary>A line that starts a reload's outcome, a line of several among them; null for none.</summary>
        public string? Outcome { get; init; }

        /// <summary>Called as the first row after <see cref="Outcome"/> is written; null for nothing.</summary>
        public Action? OnRowAfterOutcome { get; init; }

        private bool _outcomeSeen;

        public override void WriteLine(string? value)
        {
            base.WriteLine(value);
            if (value is null)
                return;
            if (value.StartsWith(cue, StringComparison.Ordinal))
                action();
            if (value.Contains(" changed: reloading", StringComparison.Ordinal))
                OnReloading?.Invoke();
            if (_outcomeSeen && IsRow(value))
            {
                OnRowAfterOutcome?.Invoke();
                _outcomeSeen = false; // once
            }
            if (
                Outcome is { } outcome
                && (
                    value.StartsWith(outcome, StringComparison.Ordinal)
                    || value.Contains("\n" + outcome, StringComparison.Ordinal)
                )
            )
            {
                _outcomeSeen = true;
            }
        }
    }

    [Fact]
    public void A_watched_run_reloads_once_for_a_burst_of_writes()
    {
        var folder = GameDataFileTests.EditedFolder("traits.yaml", static t => t + "\n");
        try
        {
            var (code, lines) = WatchedRun(
                folder.FullName,
                static file =>
                {
                    // Five writes back to back, well within the settle delay, each adding a trait: one reload, with
                    // every one of them.
                    for (var i = 0; i < 5; i++)
                    {
                        File.WriteAllText(
                            file,
                            File.ReadAllText(file)
                                .Replace(
                                    "    cheerful:",
                                    $"    w{i}: {{ look: {{ name: W, description: \"\" }} }}\n    cheerful:",
                                    StringComparison.Ordinal
                                )
                        );
                    }
                },
                "Reloaded at tick "
            );

#if LOUM_NAMES
            Assert.Equal(0, code);
            Assert.Single(lines, static l => l.StartsWith("Reloaded at tick ", StringComparison.Ordinal));
            Assert.Contains("  new bit traits.w0", lines);
            Assert.Contains("  new bit traits.w4", lines);
            Assert.True(RanOnAfter(lines, "Reloaded at tick "), "No row after the reload.");
#else
            Assert.Equal(1, code);
            Assert.Equal(RunCommand.Usage, Assert.Single(lines)); // a release build has no --watch
#endif
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

#if LOUM_NAMES
    // A watched run of the folder at 2 threads, stopped inside its reload (Ctrl+C as the reload's first line is
    // written, on the run's thread), the edit written once it watches: its exit code and lines once done.
    private static (int Code, string[] Lines) StoppedInReload(string folder)
    {
        using var stop = new CancellationTokenSource();
        using var watching = new ManualResetEventSlim();
        var output = new Cued("Watching ", watching.Set) { OnReloading = stop.Cancel };
        var run = Task.Run(() =>
            RunCommand.Run(
                [folder, "--watch", "--ticks", "60", "--threads", "2", "--rows-per-worker", "2"],
                Assets,
                output,
                stop.Token
            )
        );
        try
        {
            AwaitWatching(watching, run);
            var file = Path.Combine(folder, "traits.yaml");
            File.WriteAllText(file, File.ReadAllText(file) + "\n# edited\n");
        }
        catch
        {
            StopBeforeTheFolderGoes(stop, run);
            throw;
        }
        var code = run.GetAwaiter().GetResult();
        return (code, output.ToString().Replace("\r\n", "\n").TrimEnd().Split('\n'));
    }

    [Fact]
    public void A_run_stopped_during_a_reload_ends_on_the_reloaded_sim()
    {
        // Ctrl+C inside the reload: the wait reloads, then says stopped, and what the run reads after it (the split
        // check, with --threads and --rows-per-worker) must be the new sim's, the old one being disposed.
        var folder = GameDataFileTests.EditedFolder("traits.yaml", static t => t + "\n");
        try
        {
            var (code, lines) = StoppedInReload(folder.FullName);

            Assert.Equal(0, code);
            Assert.Contains(lines, static l => l.StartsWith("Reloaded at tick ", StringComparison.Ordinal));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_watched_run_keeps_the_old_sim_on_a_data_error_and_says_why()
    {
        var folder = GameDataFileTests.EditedFolder("traits.yaml", static t => t + "\n");
        try
        {
            var (code, lines) = WatchedRun(
                folder.FullName,
                static file => File.WriteAllText(file, "traits: ["),
                "The sim runs on as it was."
            );

            Assert.Equal(0, code);
            Assert.Contains(
                lines,
                static l => l.EndsWith("error(s): `check` lists them all.", StringComparison.Ordinal)
            );
            Assert.Contains("The sim runs on as it was.", lines);
            Assert.DoesNotContain(lines, static l => l.StartsWith("Reloaded at tick ", StringComparison.Ordinal));
            Assert.True(RanOnAfter(lines, "The sim runs on as it was."), "No row after the refused reload.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
#endif

    [Fact]
    public void A_load_refused_says_why_and_fails()
    {
        InFolder(static folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            File.WriteAllText(path, "not a save");

            var (code, lines) = Run(GameDataFileTests.Folder, "--load", path);

            Assert.Equal(1, code);
            Assert.Equal($"Couldn't load {path}: refused, NotASave.", lines[^1]);
        });
    }

    [Fact]
    public void A_unit_the_save_doesnt_hold_is_refused()
    {
        InFolder(static folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            Run(GameDataFileTests.Folder, "--ticks", "1", "--save-at", "1", path);

            var (code, lines) = Run(GameDataFileTests.Folder, "--load", path, "--unit", "99");

            Assert.Equal(1, code);
            Assert.Equal($"There's no unit 99 in {path}.", lines[^1]);
        });
    }

    [Fact]
    public void A_load_with_no_file_is_refused_with_the_usage()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--load", "");

        Assert.Equal(1, code);
        Assert.Equal(RunCommand.Usage, Assert.Single(lines));
    }

    // ---------- --search (decision 433)

    [Fact]
    public void The_search_switch_picks_what_answers_the_walks_routes_the_mosaic_unless_said()
    {
        // The same order under each search: the unit arrives under both, by its own route; and a save says which
        // tables its map's routes were built with (decision 428), the Mosaic's hash, or none under JPSW, which runs on
        // the data with its units as points (#213).
        InFolder(static folder =>
        {
            string[] moved = ["--ticks", "400", "--every", "400", "--move", "1", "40,30.5"];
            var paths = (
                Unsaid: Path.Combine(folder, "a.sav"),
                Mosaic: Path.Combine(folder, "m.sav"),
                Jpsw: Path.Combine(folder, "j.sav")
            );
            var (code, unsaid) = Run([GameDataFileTests.Folder, .. moved, "--save-at", "400", paths.Unsaid]);
            var (_, mosaic) = Run([
                GameDataFileTests.Folder,
                .. moved,
                "--search",
                "mosaic",
                "--save-at",
                "400",
                paths.Mosaic,
            ]);
            var (_, jpsw) = Run([Points(folder), .. moved, "--search", "jpsw", "--save-at", "400", paths.Jpsw]);

            Assert.Equal(0, code);
            Assert.Equal(unsaid[..^1], mosaic[..^1]); // but the line naming the save's file
            Assert.Contains(unsaid, static line => line.Contains("arrived", StringComparison.Ordinal));
            Assert.Contains(jpsw, static line => line.Contains("arrived", StringComparison.Ordinal));
            string Tables(string path) =>
                Info(path)
                    .Lines.AsValueEnumerable()
                    .Single(static line => line.StartsWith("map tables ", StringComparison.Ordinal));
            // A hash a route kind (decision 474): the real data's two bodies', and JPSW's none for its points' one.
            Assert.Matches("^map tables [0-9a-f]{16} [0-9a-f]{16}$", Tables(paths.Unsaid));
            Assert.Equal(Tables(paths.Unsaid), Tables(paths.Mosaic));
            Assert.Equal("map tables 0000000000000000", Tables(paths.Jpsw));
        });
    }

    [Fact]
    public void A_save_made_under_one_search_is_refused_under_the_other_and_loaded_with_dev_and_a_warning()
    {
        // On the data with its units as points, which JPSW takes (#213).
        InFolder(static folder =>
        {
            var points = Points(folder);
            var path = Path.Combine(folder, "a.sav");
            Run(points, "--ticks", "20", "--move", "1", "40,30.5", "--save-at", "20", path);

            var (same, _) = Run(points, "--load", path, "--ticks", "5");
            var (code, lines) = Run(points, "--load", path, "--ticks", "5", "--search", "jpsw");
            var (dev, told) = Run(points, "--load", path, "--ticks", "5", "--search", "jpsw", "--dev");

            Assert.Equal((0, 1), (same, code));
            Assert.StartsWith(
                $"Couldn't load {path}: refused, MapTablesMismatch (map 0, kind 0: saved ",
                lines[^1],
                StringComparison.Ordinal
            );
            Assert.EndsWith(", built 0000000000000000, under another search).", lines[^1], StringComparison.Ordinal);
#if LOUM_NAMES
            Assert.Equal(0, dev);
            Assert.Contains(
                told,
                static line =>
                    line.StartsWith(
                        "  warning: the map's route tables aren't the save's (map 0, kind 0: saved ",
                        StringComparison.Ordinal
                    )
            );
#else
            Assert.Equal(1, dev);
            Assert.Equal(RunCommand.Usage, Assert.Single(told)); // a release build has no --dev
#endif
        });
    }

    // `save info <file> <data>`, as Messy's command line runs it.
    private static (int Code, string[] Lines) Info(string path)
    {
        var output = new StringWriter();
        var code = Loum.Core.SaveCommand.Run(
            ["info", path, GameDataFileTests.Folder],
            Messy.Game.LoumGame.Definition,
            Assets,
            output,
            TextWriter.Null
        );
        return (code, output.ToString().ReplaceLineEndings("\n").TrimEnd().Split('\n'));
    }

    [Fact]
    public void Save_info_with_the_data_says_a_save_would_load()
    {
        InFolder(static folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            Run(GameDataFileTests.Folder, "--ticks", "1", "--save-at", "1", path);

            var (code, lines) = Info(path);

            Assert.Equal(0, code);
            Assert.Contains("tick 1", lines);
            Assert.Equal("checks before spawning units: passed", lines[^1]);
        });
    }

    [Fact]
    public void Save_info_with_the_data_says_why_a_broken_save_wouldnt_load()
    {
        InFolder(static folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            Run(GameDataFileTests.Folder, "--ticks", "1", "--save-at", "1", path);
            var bytes = File.ReadAllBytes(path);
            bytes[^40] ^= 0x10; // among the blocks: the header still reads
            File.WriteAllBytes(path, bytes);

            var (code, lines) = Info(path);

            Assert.Equal(1, code);
            Assert.Contains("tick 1", lines);
            Assert.Equal("checks before spawning units: refused, ChecksumMismatch", lines[^1]);
        });
    }

    [Fact]
    public void Save_info_with_the_data_of_a_file_that_isnt_there_says_so()
    {
        var (code, lines) = Info(Path.Combine(Path.GetTempPath(), $"messy-no-such-{Guid.NewGuid():N}.sav"));

        Assert.Equal(1, code);
        Assert.Equal("Refused: Unreadable", lines[^1]);
    }

    [Fact]
    public void A_taken_port_is_said_and_the_run_ends()
    {
        var port = FreePort();
        var taken = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
        taken.Start();
        try
        {
            var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "5", "--explorer", $"{port}");

            Assert.Equal(1, code);
            Assert.Contains(lines, static l => l.StartsWith("No Explorer: ", StringComparison.Ordinal));
        }
        finally
        {
            taken.Stop();
        }
    }

    [Fact]
    public void Move_prints_the_walkers_position_after_each_row_while_it_walks()
    {
        // A goal open on seed 1's map, so the order isn't moved and each row ends on it (40,30.5 was, until Messy's systems
        // moved to Messy.Game.Systems and reseeded the map).
        var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "60", "--every", "20", "--move", "1", "42,30.5");

        Assert.Equal(0, code);
        var walked = lines
            .AsValueEnumerable()
            .Where(static l => l.StartsWith("  unit 1  at ", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(3, walked.Length); // at 20, 40 and 60: under way all along
        Assert.All(walked, static l => Assert.EndsWith(" → 42.000,30.500", l, StringComparison.Ordinal));
        Assert.DoesNotContain(lines, static l => l.Contains("arrived", StringComparison.Ordinal));
    }

    [Fact]
    public void Move_prints_the_tick_its_unit_arrives()
    {
        var (_, longer) = Run(GameDataFileTests.Folder, "--ticks", "200", "--every", "100", "--move", "1", "40,30.5");
        Assert.Single(longer, static l => l.EndsWith("  unit 1  arrived", StringComparison.Ordinal));
        Assert.Contains(
            longer,
            static l =>
                l.StartsWith("  tick ", StringComparison.Ordinal)
                && l.EndsWith("  unit 1  arrived", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void Move_at_a_later_tick_leaves_the_unit_standing_until_then()
    {
        var (code, lines) = Run(
            GameDataFileTests.Folder,
            "--ticks",
            "40",
            "--every",
            "20",
            "--move",
            "1",
            "40,30.5",
            "--at",
            "30"
        );

        Assert.Equal(0, code);
        var walked = lines
            .AsValueEnumerable()
            .Where(static l => l.StartsWith("  unit 1  at ", StringComparison.Ordinal))
            .ToArray();
        Assert.Single(walked); // at 40, not at 20
    }

    [Fact]
    public void A_move_off_the_map_is_printed_rejected()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "5", "--move", "1", "100,100");

        Assert.Equal(0, code);
        Assert.Contains("  tick 1  order 1 rejected: OffMap", lines);
    }

    [Fact]
    public void A_move_for_a_unit_the_start_doesnt_spawn_is_refused()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "5", "--move", "99", "1,1");

        Assert.Equal(1, code);
        Assert.Contains("There's no mobile unit 99: the start spawns units 1 to 6.", lines);
    }

    [Fact]
    public void A_move_at_a_tick_the_run_doesnt_reach_is_refused()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "5", "--move", "1", "1,1", "--at", "6");

        Assert.Equal(1, code);
        Assert.Contains("--at 6 isn't a tick this run reaches: 1 to 5.", lines);
    }

    // A run saved at tick 20, then `args` run on it with --load, its file the save's.
    private static (int Code, string[] Lines, string Path) Loaded(params string[] args)
    {
        var folder = Directory.CreateTempSubdirectory("messy-move-load-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.sav");
            var (saved, _) = Run(
                GameDataFileTests.Folder,
                "--factions",
                "skeleton,goblin",
                "--ticks",
                "20",
                "--save-at",
                "20",
                path
            );
            Assert.Equal(0, saved);
            var (code, lines) = Run([GameDataFileTests.Folder, "--load", path, .. args]);
            return (code, lines, path);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_loaded_run_moves_a_unit_of_the_save()
    {
        var (code, lines, _) = Loaded("--ticks", "20", "--move", "2", "30,30");

        Assert.Equal(0, code);
        Assert.Contains(lines, static l => l.StartsWith("  unit 2  at ", StringComparison.Ordinal));
    }

    [Fact]
    public void A_loaded_runs_move_starts_after_the_saves_tick()
    {
        var (code, lines, _) = Loaded("--ticks", "20", "--move", "2", "30,30", "--at", "20");

        Assert.Equal(1, code);
        Assert.Contains("--at 20 isn't a tick this run reaches: 21 to 40.", lines);
    }

    [Fact]
    public void A_move_for_a_unit_the_save_doesnt_hold_is_refused()
    {
        var (code, lines, path) = Loaded("--ticks", "5", "--move", "9", "30,30");

        Assert.Equal(1, code);
        Assert.Contains($"There's no mobile unit 9 in {path}.", lines);
    }

    [Fact]
    public void Edit_prints_the_tick_its_tiles_change()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "5", "--edit", "10,12,4,3", "water", "--at", "3");

        Assert.Equal(0, code);
        Assert.Contains("  tick 3  edit 10,12 4x3 water", lines);
        Assert.DoesNotContain(lines, static l => l.Contains("rejected", StringComparison.Ordinal));
    }

    [Fact]
    public void An_edit_sent_with_an_input_delay_prints_the_later_tick_its_tiles_change()
    {
        // Decision 517, #384: sent before tick 3 as above, run on tick 3 + 4.
        var (code, lines) = Run(
            GameDataFileTests.Folder,
            "--ticks",
            "9",
            "--edit",
            "10,12,4,3",
            "water",
            "--at",
            "3",
            "--input-delay",
            "4"
        );

        Assert.Equal(0, code);
        Assert.Contains("  tick 7  edit 10,12 4x3 water", lines);
        Assert.DoesNotContain(lines, static l => l.Contains("tick 3  edit", StringComparison.Ordinal));
    }

    [Fact]
    public void An_edit_sent_with_an_input_delay_notes_the_units_on_its_tiles_as_its_own_tick_starts()
    {
        // #384: the whole map turned to rock on tick 1 + 3: every unit stays where it stood then, said on that tick.
        var (code, lines) = Run(
            GameDataFileTests.Folder,
            "--ticks",
            "6",
            "--edit",
            "0,0,64,64",
            "rock",
            "--input-delay",
            "3"
        );

        Assert.Equal(0, code);
        Assert.Contains("  tick 4  edit 0,0 64x64 rock", lines);
        Assert.Equal(
            6,
            lines
                .AsValueEnumerable()
                .Count(static l =>
                    l.StartsWith("  tick 4  unit ", StringComparison.Ordinal)
                    && l.Contains(" stays at ", StringComparison.Ordinal)
                )
        );
    }

    [Fact]
    public void Builders_sent_with_an_input_delay_go_to_the_site_once_it_stands()
    {
        // #384: --build's tick, unless said, is the one after the building's, the delay counted.
        var (code, lines) = Run(
            GameDataFileTests.Folder,
            "--ticks",
            "12",
            "--place",
            "warehouse",
            "45,41",
            "--at",
            "2",
            "--build",
            "45,41",
            "2,3",
            "--input-delay",
            "2"
        );

        Assert.Equal(0, code);
        Assert.Contains("  tick 4  place warehouse 45,41", lines);
        Assert.DoesNotContain(lines, static l => l.Contains("no builder sent", StringComparison.Ordinal));
    }

    [Fact]
    public void An_at_whose_command_the_input_delay_takes_past_the_run_is_refused()
    {
        var (code, lines) = Run(
            GameDataFileTests.Folder,
            "--ticks",
            "5",
            "--edit",
            "1,1,1,1",
            "rock",
            "--at",
            "5",
            "--input-delay",
            "1"
        );

        Assert.Equal(1, code);
        Assert.Contains("--at 5 isn't a tick this run reaches: 1 to 4, with --input-delay 1.", lines);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("soon")]
    public void An_input_delay_that_isnt_a_count_of_ticks_is_refused(string delay)
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "5", "--input-delay", delay);

        Assert.Equal(1, code);
        Assert.Equal(RunCommand.Usage, Assert.Single(lines));
    }

    [Fact]
    public void An_edit_off_the_map_is_printed_rejected()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "5", "--edit", "60,60,10,10", "rock");

        Assert.Equal(0, code);
        Assert.Contains("  tick 1  edit 60,60 10x10 rock rejected: OffMap", lines);
    }

    [Fact]
    public void An_edit_to_a_terrain_the_data_doesnt_have_is_refused_naming_those_it_has()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "5", "--edit", "1,1,1,1", "lava");

        Assert.Equal(1, code);
        Assert.Contains("`lava` isn't a terrain of the data: dirt, grass, rock, water.", lines);
    }

    [Fact]
    public void An_edit_at_a_tick_the_run_doesnt_reach_is_refused()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "5", "--edit", "1,1,1,1", "rock", "--at", "6");

        Assert.Equal(1, code);
        Assert.Contains("--at 6 isn't a tick this run reaches: 1 to 5.", lines);
    }

    [Theory]
    [InlineData("mosaic")]
    [InlineData("jpsw")]
    public void A_wall_across_the_map_stops_the_walker_for_want_of_a_route_and_an_order_across_it_is_rejected(
        string search
    )
    {
        // Decisions 425 and 432, seed 1's map: a wall of rock top to bottom at column 36, put up while unit 1 walks
        // east to column 45, to a point open on that map (45,31.5; 45,32.5 until the systems' reseed). It stops where
        // its next way on finds no route, said so, and never arrives; sent again once the wall stands, its order is
        // rejected the tick it runs. JPSW on the data with its units as points (#213).
        InFolder(folder => Walled(search, search == "jpsw" ? Points(folder) : GameDataFileTests.Folder));
    }

    private static void Walled(string search, string data)
    {
        string[] wall = ["--edit", "36,0,1,64", "rock", "--search", search];
        var (code, walked) = Run([
            data,
            "--ticks",
            "120",
            "--move",
            "1",
            "45,31.5",
            "--at",
            "2",
            .. wall,
            "--at",
            "22",
        ]);
        var (_, ordered) = Run([data, "--ticks", "12", "--move", "1", "45,31.5", "--at", "4", .. wall, "--at", "2"]);

        Assert.Equal(0, code);
        Assert.Contains("  tick 22  edit 36,0 1x64 rock", walked);
        Assert.Single(
            walked,
            static l =>
                l.Contains("  unit 1  stopped at ", StringComparison.Ordinal)
                && l.EndsWith(": no route to 45.000,31.500", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(walked, static l => l.Contains("arrived", StringComparison.Ordinal));
        Assert.Contains("  tick 2  edit 36,0 1x64 rock", ordered);
        Assert.Contains("  tick 4  order 2 rejected: Unreachable", ordered);
    }

    // CI's checksum runs (.forgejo/workflows/ci.yml, decision 384), their order, edit and placement as written there,
    // without their threads and checksums:
    // the edit made, the warehouse placed across the walker's way, which it is rerouted round, and it arrives. Nothing
    // else would fail if a change of the data or the seed left those runs comparing no placement. Keep them in step.
    [Theory]
    [InlineData("mosaic")]
    [InlineData("jpsw")]
    public void Cis_checksum_runs_edit_the_map_and_place_a_warehouse_across_the_walkers_way(string search)
    {
        InFolder(folder =>
        {
            var data = search == "jpsw" ? Points(folder) : GameDataFileTests.Folder;
            var (code, lines) = Run([
                data,
                "--ticks",
                "1200",
                "--every",
                "1200",
                "--move",
                "1",
                "45,32.5",
                "--at",
                "2",
                "--edit",
                "40,0,1,44",
                "rock",
                "--at",
                "20",
                "--place",
                "warehouse",
                "45,41",
                "--at",
                "255",
                "--search",
                search,
            ]);

            Assert.Equal(0, code);
            Assert.Contains("  tick 20  edit 40,0 1x44 rock", lines);
            Assert.Contains("  tick 255  place warehouse 45,41", lines);
            // The reroute the warehouse's: after it's placed, none before.
            var placed = Array.IndexOf(lines, "  tick 255  place warehouse 45,41");
            Assert.Single(
                lines[(placed + 1)..],
                static l => l.Contains("  unit 1  rerouted at ", StringComparison.Ordinal)
            );
            Assert.DoesNotContain(
                lines[..placed],
                static l => l.Contains("  unit 1  rerouted at ", StringComparison.Ordinal)
            );
            Assert.Single(lines, static l => l.EndsWith("  unit 1  arrived", StringComparison.Ordinal));
        });
    }

    // What the walkers' watcher of `run` says of unit 1 on open grass, sent twelve tiles east, with `wall` put up
    // while it walks, over 300 ticks: its lines, the rows of positions left out.
    private static string[] SaidOfAWalk(Func<int, int, SetTerrain> wall, string terrain)
    {
        using var sim = MovementTests.New(out var map, map: MovementTests.Grid(64));
        var output = new StringWriter { NewLine = "\n" };
        var options = RunCommand.Options.Parse(["folder", "--every", "1000", "--edit", "0,0,1,1", terrain])!; // !: one it reads
        RunCommand.Walkers? walkers = null;
        sim.Watch(setup => walkers = new RunCommand.Walkers(setup, options, 1_000, output, map));
        var (unit, at, _) = MovementTests.Look.On(sim).Units()[0];
        int x = at.X / 1000,
            y = at.Y / 1000;
        sim.Send(0, new MoveUnit(unit, MessyMap.Centre(x + 12, y)));
        MovementTests.Steps(sim, MovementTests.Delay + 10);
        var edit = wall(x, y);
        walkers!.Editing( // !: Watch ran the factory
            sim.Send(0, edit),
            new RunCommand.TerrainEdit(edit.X, edit.Y, edit.Width, edit.Height, terrain, null),
            sim.Tick
        );
        MovementTests.Steps(sim, 300);
        return
        [
            .. output
                .ToString()
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .AsValueEnumerable()
                .Select(line => line.Replace($"{x + 5}.000,{y}.500", "<before the wall>", StringComparison.Ordinal))
                .Select(line => line.Replace($"{x + 12}.500,{y}.500", "<goal>", StringComparison.Ordinal))
                .Select(line => line.Replace($"{x + 6},{y - 3} ", "<wall> ", StringComparison.Ordinal)),
        ];
    }

    [Fact]
    public void A_walker_whose_way_an_edit_cuts_is_printed_rerouted_where_it_stops_then_arrived()
    {
        // Decision 432: a wall of seven tiles across its line, with a way round. It stops at the end of the last
        // step before the wall and asks its way on, said the tick it does; then it arrives.
        var said = SaidOfAWalk(
            static (x, y) => SetTerrain.Of(GameDataFileTests.Data, Messy.Content.Terrains.Rock, x + 6, y - 3, 1, 7),
            "rock"
        );

        Assert.Equal(3, said.Length);
        Assert.Equal($"  tick {MovementTests.Delay + 11}  edit <wall> 1x7 rock", said[0]);
        Assert.Matches("^  tick [0-9]+  unit 1  rerouted at <before the wall>: its way to <goal> is cut$", said[1]);
        Assert.Matches("^  tick [0-9]+  unit 1  arrived$", said[2]);
    }

    [Fact]
    public void A_walker_whose_way_on_was_asked_before_an_edit_goes_round_it_with_no_reroute_said()
    {
        // Decision 450, amending 432: ordered west, where no other unit of the start stands, its way on asked; a wall
        // put right in front of it before the answer comes. The edit asks it again of the map as edited, due on the
        // same tick: the answer goes round the wall, so the walker never asks again where it stands, and nothing but
        // the edit and its arrival is said.
        using var sim = MovementTests.New(out var map, map: MovementTests.Grid(64));
        var output = new StringWriter { NewLine = "\n" };
        var options = RunCommand.Options.Parse(["folder", "--every", "1000", "--edit", "0,0,1,1", "rock"])!; // !: one it reads
        RunCommand.Walkers? walkers = null;
        sim.Watch(setup => walkers = new RunCommand.Walkers(setup, options, 1_000, output, map));
        var (unit, at, _) = MovementTests.Look.On(sim).Units()[0];
        int x = at.X / 1000,
            y = at.Y / 1000;
        sim.Send(0, new MoveUnit(unit, MessyMap.Centre(x - 8, y)));
        walkers!.Ordering(unit, sim.Tick + 1); // !: Watch ran the factory
        sim.Step();
        var wall = SetTerrain.Of(GameDataFileTests.Data, Messy.Content.Terrains.Rock, x - 1, y - 2, 1, 5);
        walkers.Editing(sim.Send(0, wall), new RunCommand.TerrainEdit(wall.X, wall.Y, 1, 5, "rock", null), sim.Tick);
        MovementTests.Steps(sim, 300);

        var said = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, said.Length);
        Assert.Equal($"  tick 2  edit {x - 1},{y - 2} 1x5 rock", said[0]);
        Assert.Matches("^  tick [0-9]+  unit 1  arrived$", said[1]);
    }

    [Fact]
    public void An_edit_that_changes_tiles_and_a_building_on_one_tick_are_each_said_as_changing_the_map()
    {
        // Grass turned to dirt, the building beside it: two edits of the map, the edit's its own.
        var said = SaidOfAPlace(static (x, y) => (x + 5, y), static (_, _, _, _) => { }, edit: "dirt");
        var (x, y) = FirstTile();

        Assert.Equal([$"  tick 1  edit {x - 4},{y} 1x1 dirt", $"  tick 1  place warehouse {x + 5},{y}"], said);
    }

    // What the walkers' watcher of `run` says, on open grass, of an edit sent before tick 1 + `before` and the
    // ticks after it, `edit` given unit 1's tile and the sim: its lines.
    private static string[] SaidOfAnEdit(
        Func<int, int, SetTerrain> edit,
        string terrain,
        Action<Loum.Core.Sim, Loum.Core.SimId, int, int> before
    )
    {
        using var sim = MovementTests.New(out var map, map: MovementTests.Grid(64));
        var output = new StringWriter { NewLine = "\n" };
        var options = RunCommand.Options.Parse(["folder", "--every", "1000", "--edit", "0,0,1,1", terrain])!; // !: one it reads
        RunCommand.Walkers? walkers = null;
        sim.Watch(setup => walkers = new RunCommand.Walkers(setup, options, 1_000, output, map));
        var (unit, at, _) = MovementTests.Look.On(sim).Units()[0];
        int x = at.X / 1000,
            y = at.Y / 1000;
        before(sim, unit, x, y);
        var sent = edit(x, y);
        walkers!.Editing( // !: Watch ran the factory
            sim.Send(0, sent),
            new RunCommand.TerrainEdit(sent.X, sent.Y, sent.Width, sent.Height, terrain, null),
            sim.Tick
        );
        MovementTests.Steps(sim, 300);
        return output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public void A_unit_an_edit_moves_off_its_tile_is_printed_with_where_it_went()
    {
        // Decision 442: unit 1, standing, its tile turned to rock: moved onto the east tile's west edge.
        var said = SaidOfAnEdit(
            static (x, y) => SetTerrain.Of(GameDataFileTests.Data, Messy.Content.Terrains.Rock, x, y, 1, 1),
            "rock",
            static (_, _, _, _) => { }
        );
        var (x, y) = FirstTile();

        Assert.Equal(
            [
                $"  tick 1  edit {x},{y} 1x1 rock",
                $"  tick 1  unit 1  moved from {x}.500,{y}.500 to {x + 1}.000,{y}.500, its tile closed by the edit",
            ],
            said
        );
    }

    [Fact]
    public void A_walker_an_edit_moves_off_its_tile_is_printed_moved_then_arrived()
    {
        // Decision 442: unit 1 sent eight tiles west, where no other unit of the start stands, its tile turned to rock
        // under it part-way: moved, said once, no way cut said of it besides, and it arrives.
        var said = SaidOfAnEdit(
            static (x, y) => SetTerrain.Of(GameDataFileTests.Data, Messy.Content.Terrains.Rock, x - 3, y, 1, 1),
            "rock",
            static (sim, unit, x, y) =>
            {
                sim.Send(0, new MoveUnit(unit, MessyMap.Centre(x - 8, y)));
                var look = MovementTests.Look.On(sim);
                for (var tick = 0; tick < 200 && look.Units()[0].At.X / 1000 != x - 3; tick++)
                    sim.Step(); // until it's on the third tile west, part-way across it
                Assert.Equal(x - 3, look.Units()[0].At.X / 1000);
            }
        );

        Assert.Equal(3, said.Length);
        Assert.Matches("^  tick [0-9]+  edit [0-9]+,[0-9]+ 1x1 rock$", said[0]);
        Assert.Matches(
            "^  tick [0-9]+  unit 1  moved from [0-9.]+,[0-9.]+ to [0-9.]+,[0-9.]+, its tile closed by the edit$",
            said[1]
        );
        Assert.Matches("^  tick [0-9]+  unit 1  arrived$", said[2]);
    }

    [Fact]
    public void A_unit_an_edit_leaves_no_tile_to_cross_is_printed_staying_where_it_is()
    {
        // Decision 442: the whole map turned to rock. Unit 1 has nowhere to go: it stays, said so.
        var said = SaidOfAnEdit(
            static (_, _) => SetTerrain.Of(GameDataFileTests.Data, Messy.Content.Terrains.Rock, 0, 0, 64, 64),
            "rock",
            static (_, _, _, _) => { }
        );
        var (x, y) = FirstTile();

        Assert.Equal("  tick 1  edit 0,0 64x64 rock", said[0]);
        Assert.Contains(
            $"  tick 1  unit 1  stays at {x}.500,{y}.500, a tile it can no longer cross: its kind crosses none of the map",
            said
        );
        Assert.Equal(
            said.Length - 1,
            said.AsValueEnumerable().Count(static l => l.Contains(" stays at ", StringComparison.Ordinal))
        );
    }

    // Unit 1's tile on open grass.
    private static (int X, int Y) FirstTile()
    {
        using var sim = MovementTests.New(map: MovementTests.Grid(64));
        var at = MovementTests.Look.On(sim).Units()[0].At;
        return (at.X / 1000, at.Y / 1000);
    }

    [Fact]
    public void A_unit_ordered_to_the_point_it_stands_on_while_it_waits_is_not_said_stopped_for_want_of_a_route()
    {
        // An order run for a unit is its walk's doing on that tick: sent where it stands, waiting for its way on, it
        // stands there with that for its goal, and nothing is said of a route lost.
        using var sim = MovementTests.New(out var map, map: MovementTests.Grid(64));
        var output = new StringWriter { NewLine = "\n" };
        var options = RunCommand.Options.Parse(["folder", "--every", "1000", "--move", "1", "1,1"])!; // !: one it reads
        RunCommand.Walkers? walkers = null;
        sim.Watch(setup => walkers = new RunCommand.Walkers(setup, options, 1_000, output, map));
        var (unit, at, _) = MovementTests.Look.On(sim).Units()[0];
        sim.Send(0, new MoveUnit(unit, at with { X = at.X + 8_000 }));
        walkers!.Ordering(unit, sim.Tick + 1); // !: Watch ran the factory
        sim.Step(); // it waits where it stands for its way on
        sim.Send(0, new MoveUnit(unit, at));
        walkers.Ordering(unit, sim.Tick + 1);
        MovementTests.Steps(sim, 20);

        Assert.Equal("", output.ToString());
    }

    [Fact]
    public void An_edit_to_the_terrain_its_tiles_have_is_printed_as_changing_nothing_and_the_walker_arrives()
    {
        var said = SaidOfAWalk(
            static (x, y) => SetTerrain.Of(GameDataFileTests.Data, Messy.Content.Terrains.Grass, x + 6, y - 3, 1, 7),
            "grass"
        );

        Assert.Equal(2, said.Length);
        Assert.Equal($"  tick {MovementTests.Delay + 11}  edit <wall> 1x7 grass: its tiles were that already", said[0]);
        Assert.Matches("^  tick [0-9]+  unit 1  arrived$", said[1]);
    }

    [Fact]
    public void Edit_is_read_as_a_rectangle_of_tiles_and_a_terrains_key()
    {
        var options = RunCommand.Options.Parse(["folder", "--edit", "30,20,1,20", "rock"])!; // !: a command line it reads

        Assert.Equal(new RunCommand.TerrainEdit(30, 20, 1, 20, "rock", null), options.Edit);
        Assert.Equal("30,20 1x20 rock", options.Edit!.ToString()); // !: just read
        var data = GameDataFileTests.Data;
        Assert.Equal(SetTerrain.Of(data, Messy.Content.Terrains.Rock, 30, 20, 1, 20), options.Edit.Command(data));
        // A key the data hasn't, which only a reload can leave: a terrain that is none, for the sim to reject.
        Assert.True((options.Edit with { Terrain = "lava" }).Command(data).Terrain.IsNone);
    }

    [Fact]
    public void At_goes_with_the_move_or_the_edit_it_follows_and_one_before_both_with_the_first()
    {
        string[] move = ["--move", "1", "1,1"];
        string[] edit = ["--edit", "1,1,2,2", "rock"];
        var each = RunCommand.Options.Parse(["folder", .. move, "--at", "5", .. edit, "--at", "9"])!; // !: read
        var swapped = RunCommand.Options.Parse(["folder", .. edit, "--at", "9", .. move, "--at", "5"])!;
        var before = RunCommand.Options.Parse(["folder", "--at", "7", .. edit, .. move])!;
        var one = RunCommand.Options.Parse(["folder", .. move, .. edit, "--at", "9"])!;

        Assert.Equal((5L, 9L), (each.Move!.At, each.Edit!.At)); // !: read
        Assert.Equal((5L, 9L), (swapped.Move!.At, swapped.Edit!.At));
        Assert.Equal((null, 7L), (before.Move!.At, before.Edit!.At));
        Assert.Equal((null, 9L), (one.Move!.At, one.Edit!.At));
    }

    [Theory]
    [InlineData("--edit", "1,1,1,1")] // no terrain
    [InlineData("--edit", "1,1,1", "rock")] // three numbers
    [InlineData("--edit", "1,1,1,1,1", "rock")]
    [InlineData("--edit", "1,1,0,1", "rock")] // no tile
    [InlineData("--edit", "1,1,1,0", "rock")]
    [InlineData("--edit", "-1,1,1,1", "rock")]
    [InlineData("--edit", "1.5,1,1,1", "rock")] // whole tiles
    [InlineData("--edit", "x,1,1,1", "rock")]
    [InlineData("--edit", "1,1,1,1", "--events")] // an option where the terrain goes
    [InlineData("--edit", "1,1,1,1", "rock", "--at", "0")]
    [InlineData("--edit", "1,1,1,1", "rock", "--at", "2", "--at", "3")] // two ticks for one edit
    [InlineData("--move", "1", "1,1", "--at", "2", "--at", "3")]
    [InlineData("--at", "2", "--at", "3", "--edit", "1,1,1,1", "rock")]
    public void An_edit_that_isnt_one_is_refused_with_the_usage(params string[] words)
    {
        Assert.Null(RunCommand.Options.Parse(["folder", .. words]));
    }

    [Fact]
    public void Place_prints_the_tick_its_building_stands()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "5", "--place", "warehouse", "42,32", "--at", "3");

        Assert.Equal(0, code);
        Assert.Contains("  tick 3  place warehouse 42,32", lines);
        Assert.DoesNotContain(lines, static l => l.Contains("rejected", StringComparison.Ordinal));
    }

    [Fact]
    public void A_place_off_the_map_is_printed_rejected_with_its_reason()
    {
        // The warehouse is three tiles wide: on column 0, its west column is off the map.
        var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "5", "--place", "warehouse", "0,30");

        Assert.Equal(0, code);
        Assert.Contains("  tick 1  place warehouse 0,30 rejected: OffMap", lines);
    }

    [Fact]
    public void A_place_of_a_building_the_data_doesnt_have_is_refused_naming_those_it_has()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "5", "--place", "castle", "30,30");
        var known = GameDataFileTests
            .Data.Ids<BuildingEntry>()
            .AsValueEnumerable()
            .Select(GameDataFileTests.Data.Key)
            .JoinToString(", ");

        Assert.Equal(1, code);
        Assert.Contains($"`castle` isn't a building of the data: {known}.", lines);
    }

    [Fact]
    public void A_place_at_a_tick_the_run_doesnt_reach_is_refused()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "5", "--place", "warehouse", "30,30", "--at", "6");

        Assert.Equal(1, code);
        Assert.Contains("--at 6 isn't a tick this run reaches: 1 to 5.", lines);
    }

    [Fact]
    public void Build_reads_the_sites_tile_its_units_and_its_tick()
    {
        var build = RunCommand.Options.Parse(["folder", "--build", "43,29", "2,3,4", "--at", "5"])!.Build!; // !: it reads
        var early = RunCommand.Options.Parse(["folder", "--at", "3", "--build", "43,29", "2"])!.Build!; // !: as above

        Assert.Equal((43, 29, 5L), (build.X, build.Y, build.At));
        Assert.Equal([2L, 3L, 4L], build.Units);
        Assert.Equal(3L, early.At); // an `--at` before it, the first's to come
        Assert.Null(RunCommand.Options.Parse(["folder", "--build", "43,29", "2"])!.Build!.At); // the default, below
    }

    [Theory]
    [InlineData("--build", "43,29")]
    [InlineData("--build", "43", "2")]
    [InlineData("--build", "43,29", "two")]
    [InlineData("--build", "43,29", "0")]
    [InlineData("--build", "43,29", "2,,3")]
    [InlineData("--build", "43,29", "2,3,2")]
    [InlineData("--build", "43,29", "2", "--at", "3", "--at", "4")]
    [InlineData("--at", "3")]
    public void A_build_that_isnt_one_is_refused_with_the_usage(params string[] words)
    {
        Assert.Null(RunCommand.Options.Parse(["folder", .. words]));
    }

    // The warehouse placed, three units sent to build it the tick after: the site's points with each row, then the tick
    // it's built, and no row after.
    [Fact]
    public void Build_prints_the_sites_points_with_each_row_and_the_tick_its_built()
    {
        string[] args = ["--ticks", "600", "--every", "200", "--place", "warehouse", "42,32", "--at", "2"];
        var (code, lines) = Run([GameDataFileTests.Folder, .. args, "--build", "42,32", "2,3,4"]);
        var rows = lines
            .AsValueEnumerable()
            .Where(static l => l.StartsWith("  site 42,32  ", StringComparison.Ordinal));
        var built = lines
            .AsValueEnumerable()
            .Where(static l => l.EndsWith("  site 42,32 built", StringComparison.Ordinal));

        Assert.Equal(0, code);
        Assert.NotEmpty(rows.ToArray());
        Assert.All(rows.ToArray(), static row => Assert.EndsWith("/1000 points", row, StringComparison.Ordinal));
        var line = Assert.Single(built.ToArray());
        Assert.StartsWith("  tick ", line, StringComparison.Ordinal);
        var after = lines.AsSpan(Array.IndexOf(lines, line) + 1).ToArray();
        Assert.Contains(after, static l => l.TrimStart().StartsWith("600 ", StringComparison.Ordinal)); // a row came after it
        Assert.DoesNotContain(after, static l => l.StartsWith("  site 42,32  ", StringComparison.Ordinal)); // without it
        Assert.DoesNotContain(lines, static l => l.Contains("rejected", StringComparison.Ordinal));
    }

    // A wall of rock down the map between the start and the site: the order is printed rejected by its own reason, a
    // build's, not as a move's.
    [Fact]
    public void A_build_order_rejected_is_printed_by_its_reason()
    {
        string[] args = ["--ticks", "5", "--edit", "38,0,1,64", "rock", "--at", "1", "--place", "warehouse", "42,32"];
        var (code, lines) = Run([GameDataFileTests.Folder, .. args, "--at", "1", "--build", "42,32", "2", "--at", "3"]);

        Assert.Equal(0, code);
        Assert.Contains("  tick 3  build order 3 rejected: Unreachable", lines);
        Assert.DoesNotContain("  tick 3  order 3 rejected: ", string.Join("\n", lines), StringComparison.Ordinal);
    }

    [Fact]
    public void A_build_on_a_tile_no_site_stands_on_sends_nothing_and_says_so()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "5", "--build", "30,30", "2", "--at", "2");

        Assert.Equal(0, code);
        Assert.Contains("  tick 2  no site under construction at 30,30: no builder sent", lines);
    }

    [Theory]
    [InlineData("There's no mobile unit 999: the start spawns units 1 to ", "--build", "42,32", "999")]
    [InlineData("--at 6 isn't a tick this run reaches: 1 to 5.", "--build", "42,32", "2", "--at", "6")]
    [InlineData(
        "--at 3 is before the building stands: --build comes after --place's tick, 3.",
        "--place",
        "warehouse",
        "42,32",
        "--at",
        "3",
        "--build",
        "42,32",
        "2",
        "--at",
        "3"
    )]
    [InlineData(
        "--build comes the tick after --place's, 6, which this run doesn't reach (1 to 5)",
        "--place",
        "warehouse",
        "42,32",
        "--at",
        "5",
        "--build",
        "42,32",
        "2"
    )]
    public void A_build_the_run_cant_send_is_refused_before_it_starts(string said, params string[] words)
    {
        var (code, lines) = Run([GameDataFileTests.Folder, "--ticks", "5", .. words]);

        Assert.Equal(1, code);
        Assert.Contains(lines, l => l.StartsWith(said, StringComparison.Ordinal));
    }

    // A save after a placement: `save dump` lists the building, where it stands and which by key (#280).
    [Fact]
    public void A_building_placed_in_a_run_is_listed_by_save_dump()
    {
        var folder = Directory.CreateTempSubdirectory("messy-place-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.sav");
            string[] args = ["--ticks", "5", "--place", "warehouse", "42,32", "--at", "2", "--save-at", "3", path];
            var (code, _) = Run([GameDataFileTests.Folder, .. args]);
            using var dump = new StringWriter();

            Assert.Equal(0, code);
            Assert.Equal(0, Loum.Core.SaveCommand.Run(["dump", path], dump, TextWriter.Null));
            var lines = dump.ToString().ReplaceLineEndings("\n").Split('\n');
            var at = Array.FindIndex(
                lines,
                static l => l.StartsWith("table Messy::Game::BuildingTile: 1 rows", StringComparison.Ordinal)
            );
            Assert.True(at >= 0, "No building in the dump.");
            Assert.Equal("  0: At.X=42500 At.Y=32500 Building=buildings.warehouse", lines[at + 1]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_unit_a_building_is_placed_on_is_printed_moved_off_it()
    {
        // Decision 442: unit 1, standing, a warehouse placed on its tile, its centre a tile east: moved off, said so, by
        // the building, and so is each unit standing on another tile the warehouse covers, three of them, each its line.
        var said = SaidOfAPlace(static (x, y) => (x + 1, y), static (_, _, _, _) => { });
        var (x, y) = FirstTile();

        Assert.Equal(5, said.Length);
        Assert.Equal($"  tick 1  place warehouse {x + 1},{y}", said[0]);
        Assert.Matches(
            $"^  tick 1  unit 1  moved from {x}\\.500,{y}\\.500 to [0-9.]+,[0-9.]+, its tile closed by the building$",
            said[1]
        );
        Assert.All(
            said[2..],
            static line =>
                Assert.Matches(
                    "^  tick 1  unit [0-9]+  moved from [0-9.]+,[0-9.]+ to [0-9.]+,[0-9.]+, its tile closed by the building$",
                    line
                )
        );
    }

    [Fact]
    public void A_walker_whose_way_a_building_cuts_is_printed_rerouted_then_arrived()
    {
        // Unit 1 sent twelve tiles east, a warehouse placed across its line ahead of it: its way cut, it asks on and
        // goes round.
        var said = SaidOfAPlace(
            static (x, y) => (x + 8, y),
            static (sim, unit, x, y) =>
            {
                sim.Send(0, new MoveUnit(unit, MessyMap.Centre(x + 12, y)));
                MovementTests.Steps(sim, MovementTests.Delay + 10);
            }
        );

        Assert.Equal(3, said.Length);
        Assert.Matches("^  tick [0-9]+  place warehouse [0-9]+,[0-9]+$", said[0]);
        Assert.Matches(
            "^  tick [0-9]+  unit 1  rerouted at [0-9.]+,[0-9.]+: its way to [0-9.]+,[0-9.]+ is cut$",
            said[1]
        );
        Assert.Matches("^  tick [0-9]+  unit 1  arrived$", said[2]);
    }

    [Fact]
    public void A_building_rejected_is_printed_with_its_reason_and_moves_no_unit()
    {
        // On unit 1's tile, the map read-only (decision 490): nothing placed, and no unit its footprint would cover moved.
        var said = SaidOfAPlace(static (x, y) => (x, y), static (_, _, _, _) => { }, readOnly: true);
        var (x, y) = FirstTile();

        Assert.Equal([$"  tick 1  place warehouse {x},{y} rejected: ReadOnlyMap"], said);
    }

    [Fact]
    public void An_edit_and_a_building_on_one_tick_are_each_said_and_the_edit_still_says_it_changed_nothing()
    {
        // The edit to the terrain its tiles have, the building beside it: the map's one edit is the building's.
        var said = SaidOfAPlace(static (x, y) => (x + 5, y), static (_, _, _, _) => { }, edit: "grass");
        var (x, y) = FirstTile();

        Assert.Equal(
            [
                $"  tick 1  edit {x - 4},{y} 1x1 grass: its tiles were that already",
                $"  tick 1  place warehouse {x + 5},{y}",
            ],
            said
        );
    }

    // What the walkers' watcher of `run` says, on open grass whose map knows the data's buildings, read-only when
    // `readOnly` says, of a warehouse sent on the tile `place` gives unit 1's, after `before` was given the sim, unit 1
    // and its tile, and the ticks after it: its lines. With `edit`, the tile four west of unit 1's turned to that
    // terrain, sent just before the building, as `run` sends both on one tick.
    private static string[] SaidOfAPlace(
        Func<int, int, (int X, int Y)> place,
        Action<Loum.Core.Sim, Loum.Core.SimId, int, int> before,
        string? edit = null,
        bool readOnly = false
    )
    {
        var grid = MovementTests.Grid(64);
        var objects = MessyObjects.Of(GameDataFileTests.Points);
        var map = new MessyMap(grid.Terrains, 64, [.. grid.Tiles], objects, []) { ReadOnly = readOnly };
        using var sim = MovementTests.New(map: map);
        var output = new StringWriter { NewLine = "\n" };
        var options = RunCommand.Options.Parse(["folder", "--every", "1000", "--place", "warehouse", "0,0"])!; // !: one it reads
        RunCommand.Walkers? walkers = null;
        sim.Watch(setup => walkers = new RunCommand.Walkers(setup, options, 1_000, output, map));
        var (unit, at, _) = MovementTests.Look.On(sim).Units()[0];
        int x = at.X / 1000,
            y = at.Y / 1000;
        before(sim, unit, x, y);
        if (edit is not null)
        {
            var terrain = new RunCommand.TerrainEdit(x - 4, y, 1, 1, edit, null);
            walkers!.Editing(sim.Send(0, terrain.Command(GameDataFileTests.Data)), terrain, sim.Tick); // !: Watch ran the factory
        }
        var (px, py) = place(x, y);
        walkers!.Placing( // !: Watch ran the factory
            sim.Send(0, PlaceBuilding.Of(GameDataFileTests.Points, Messy.Content.Buildings.Warehouse, px, py)),
            new RunCommand.BuildingPlace("warehouse", px, py, null),
            sim.Tick
        );
        MovementTests.Steps(sim, 300);
        return output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public void Place_is_read_as_a_buildings_key_and_a_tile()
    {
        var options = RunCommand.Options.Parse(["folder", "--place", "warehouse", "30,31"])!; // !: a command line it reads

        Assert.Equal(new RunCommand.BuildingPlace("warehouse", 30, 31, null), options.Place);
        Assert.Equal("warehouse 30,31", options.Place!.ToString()); // !: just read
        var data = GameDataFileTests.Data;
        Assert.Equal(PlaceBuilding.Of(data, Messy.Content.Buildings.Warehouse, 30, 31), options.Place.Command(data));
        // A key the data hasn't, which only a reload can leave: a building that is none, for the sim to reject.
        Assert.True((options.Place with { Building = "castle" }).Command(data).Building.IsNone);
    }

    [Fact]
    public void At_goes_with_the_place_it_follows_as_with_a_move_or_an_edit()
    {
        string[] place = ["--place", "warehouse", "1,1"];
        string[] edit = ["--edit", "1,1,2,2", "rock"];
        var each = RunCommand.Options.Parse(["folder", .. place, "--at", "5", .. edit, "--at", "9"])!; // !: read
        var before = RunCommand.Options.Parse(["folder", "--at", "7", .. place, .. edit])!;
        var one = RunCommand.Options.Parse(["folder", .. edit, .. place, "--at", "9"])!;

        Assert.Equal((5L, 9L), (each.Place!.At, each.Edit!.At)); // !: read
        Assert.Equal((7L, null), (before.Place!.At, before.Edit!.At));
        Assert.Equal((9L, null), (one.Place!.At, one.Edit!.At));
    }

    [Theory]
    [InlineData("--place", "warehouse")] // no tile
    [InlineData("--place", "warehouse", "1")]
    [InlineData("--place", "warehouse", "1,1,1")]
    [InlineData("--place", "warehouse", "1.5,1")] // whole tiles
    [InlineData("--place", "warehouse", "-1,1")]
    [InlineData("--place", "warehouse", "x,1")]
    [InlineData("--place", "--events", "1,1")] // an option where the building goes
    [InlineData("--place", "warehouse", "1,1", "--at", "0")]
    [InlineData("--place", "warehouse", "1,1", "--at", "2", "--at", "3")] // two ticks for one building
    public void A_place_that_isnt_one_is_refused_with_the_usage(params string[] words)
    {
        Assert.Null(RunCommand.Options.Parse(["folder", .. words]));
    }

#if LOUM_NAMES
    [Fact]
    public void Dev_has_an_edit_checked_against_a_fresh_build_and_says_nothing_while_it_matches()
    {
        // Decision 430: --dev with an edit and no save; the check runs on a path worker, the run waits for it at its
        // end, and an edit that left a fresh build's tables is no warning.
        var (code, lines) = Run(GameDataFileTests.Folder, "--ticks", "5", "--edit", "10,12,4,3", "rock", "--dev");

        Assert.Equal(0, code);
        Assert.Contains("  tick 1  edit 10,12 4x3 rock", lines);
        Assert.DoesNotContain(lines, static l => l.Contains("warning", StringComparison.Ordinal));
        Assert.Null(RunCommand.Options.Parse(["folder", "--dev"])); // still nothing alone: no save, no edit
        Assert.NotNull(RunCommand.Options.Parse(["folder", "--dev", "--place", "warehouse", "1,1"])); // a building checked as an edit
    }

    [Fact]
    public void A_mismatch_is_printed_as_a_warning_naming_its_tick_kind_and_storage_tile()
    {
        Assert.Equal(
            "  warning: the map's route tables after the edit of tick 40 aren't a fresh build's: kind 1, the storage tile at 64,128 (decision 430)",
            RunCommand.MismatchLine(new Loum.Core.MapEditMismatch(40, 1, 64, 128))
        );
    }
#endif

    [Theory]
    [InlineData("--move", "1", "40,30.5")]
    [InlineData("--move", "3", "0.001,7")]
    public void Move_is_read_in_tiles_as_milli_tiles(params string[] words)
    {
        var options = RunCommand.Options.Parse(["folder", .. words])!; // !: a command line it reads

        Assert.NotNull(options.Move);
        Assert.Null(options.Move.At);
        Assert.Equal(words[1] == "1" ? new Messy.Game.Position(40_000, 30_500) : new(1, 7_000), options.Move.To);
    }

    [Fact]
    public void At_goes_with_move_in_either_order()
    {
        Assert.Equal(5, RunCommand.Options.Parse(["folder", "--move", "1", "1,1", "--at", "5"])!.Move!.At); // !: read
        Assert.Equal(5, RunCommand.Options.Parse(["folder", "--at", "5", "--move", "1", "1,1"])!.Move!.At);
    }

    [Theory]
    [InlineData("--at", "5")] // a tick for no order
    [InlineData("--move", "1")] // no point
    [InlineData("--move", "0", "1,1")] // no unit 0
    [InlineData("--move", "1", "1")] // one coordinate
    [InlineData("--move", "1", "1,2,3")]
    [InlineData("--move", "1", "1.0001,2")] // past a milli-tile
    [InlineData("--move", "1", "-1,2")]
    [InlineData("--move", "1", "x,2")]
    [InlineData("--move", "1", "9999999,2")] // past an int of milli-tiles
    [InlineData("--move", "1", "1,1", "--at", "0")]
    public void A_move_that_isnt_one_is_refused_with_the_usage(params string[] words)
    {
        Assert.Null(RunCommand.Options.Parse(["folder", .. words]));
    }

    [Fact]
    public void A_run_on_a_map_file_says_it_read_it_and_walks_on_it_in_a_dev_build()
    {
        var folder = Directory.CreateTempSubdirectory("messy-map-run-");
        try
        {
            var path = Path.Combine(folder.FullName, "seed1.map");
            Assert.True(MosaicMapsCommand.Generated(GameDataFileTests.Data, 1, path, [], TextWriter.Null));

            var (code, lines) = Run(GameDataFileTests.Folder, "--map", path, "--ticks", "40", "--every", "40");

#if LOUM_NAMES
            Assert.Equal(0, code);
            Assert.Contains(
                $"Map read from {path}: 64 by 64 tiles, terrains grass, dirt, rock; 220 map object(s); read-only",
                lines
            );
            Assert.Contains(lines, static line => line.TrimStart().StartsWith("40 ", StringComparison.Ordinal));
#else
            Assert.Equal(1, code);
            Assert.Equal(RunCommand.Usage, Assert.Single(lines)); // a release build has no --map
#endif
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

#if LOUM_NAMES
    [Theory]
    [InlineData("--edit", "1,1,2,2", "rock")]
    [InlineData("--place", "warehouse", "1,1")]
    [InlineData("--save-at", "10", "a.sav")]
    [InlineData("--load", "a.sav")]
    [InlineData("--watch")]
    public void A_run_on_a_map_file_refuses_an_edit_a_building_a_save_a_load_and_a_reload_saying_why(
        params string[] words
    )
    {
        var (code, lines) = Run([GameDataFileTests.Folder, .. words, "--map", "none.map"]);

        Assert.Equal(1, code);
        var line = Assert.Single(lines);
        Assert.StartsWith("With --map, ", line, StringComparison.Ordinal);
        Assert.EndsWith($"leave out {words[0]}.", line, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("(decision 490)", line, StringComparison.Ordinal);
    }

    [Fact]
    public void A_map_file_that_doesnt_parse_is_refused_saying_its_line()
    {
        var folder = Directory.CreateTempSubdirectory("messy-map-run-");
        try
        {
            var path = Path.Combine(folder.FullName, "broken.map");
            File.WriteAllText(path, "# a map\nmosaic-map 2\n");

            var (code, lines) = Run(GameDataFileTests.Folder, "--map", path);

            Assert.Equal(1, code);
            Assert.Equal([$"{path}: refused at line 2: 2 isn't within 1 to 1"], lines);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_map_file_that_cant_be_read_is_refused_saying_why()
    {
        var folder = Directory.CreateTempSubdirectory("messy-map-run-");
        try
        {
            var missing = Path.Combine(folder.FullName, "none.map");

            var (code, lines) = Run(GameDataFileTests.Folder, "--map", missing);

            Assert.Equal(1, code);
            Assert.StartsWith($"Couldn't read {missing}: ", Assert.Single(lines), StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
#endif

#if LOUM_NAMES
    [Fact]
    public void A_run_with_orders_walks_each_drawn_order_in_turn_and_stops_once_all_arrived()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--orders", "8", "--ticks", "100000", "--every", "100000");

        Assert.Equal(0, code);
        Assert.Contains("Orders: 8 drawn of 8, from seed 1.", lines);
        var walked = lines
            .AsValueEnumerable()
            .Where(static l => l.StartsWith("  order ", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(8, walked.Length);
        Assert.All(walked, static line => Assert.Contains(" arrived after ", line, StringComparison.Ordinal));
        Assert.Contains(lines, static l => l.StartsWith("Every order done at tick ", StringComparison.Ordinal));
        Assert.Equal("Orders: 8 drawn, 8 sent, 8 arrived, 0 rejected, let go or still walking, 0 not sent.", lines[^1]);
    }

    [Fact]
    public void A_run_whose_orders_are_done_ends_with_its_row_and_the_units_traits_at_that_tick()
    {
        var (code, lines) = Run(
            GameDataFileTests.Folder,
            "--orders",
            "4",
            "--ticks",
            "100000",
            "--every",
            "100000",
            "--unit",
            "1"
        );

        Assert.Equal(0, code);
        var done = Assert.Single(
            lines,
            static l => l.StartsWith("Every order done at tick ", StringComparison.Ordinal)
        );
        var tick = done["Every order done at tick ".Length..done.IndexOf(':', StringComparison.Ordinal)];
        Assert.Contains(lines, l => l.TrimStart().StartsWith($"{tick} ", StringComparison.Ordinal));
        Assert.Contains($"unit 1, after tick {tick}:", lines);
    }

    [Fact]
    public void An_orders_row_names_its_kind_of_movement_and_the_radius_its_unit_walked_with()
    {
        InFolder(static folder =>
        {
            var path = Path.Combine(folder, "orders.csv");
            var (code, _) = Run(
                GameDataFileTests.Folder,
                "--orders",
                "5",
                "--ticks",
                "100000",
                "--every",
                "100000",
                "--orders-out",
                path
            );
            Assert.Equal(0, code);

            var rows = File.ReadAllLines(path);
            Assert.Equal(
                "order,unit,kind,movement,radius,from_x,from_y,goal_x,goal_y,ran,arrived,ticks,walked,walked_exact,route_cost,box,outcome",
                rows[0]
            );
            // Decision 495: the data's one kind of movement, walk, at place 0; the route kinds by body key, `large`
            // (0.4 tile) before `small` (0.2 tile). Seed 1's first unit is a small one; a row is written as its order ends.
            Assert.StartsWith(
                "0,1,1,0,200,",
                rows[1..].AsValueEnumerable().First(static r => r.StartsWith("0,", StringComparison.Ordinal)),
                StringComparison.Ordinal
            );
            Assert.All(
                rows[1..],
                static r => Assert.Contains(string.Join(',', r.Split(',')[2..5]), (string[])["0,0,400", "1,0,200"])
            );
        });
    }

    [Fact]
    public void Orders_draw_the_same_pairs_under_either_search_and_write_a_row_each()
    {
        InFolder(static folder =>
        {
            var points = Points(folder);
            string[] paths = [Path.Combine(folder, "mosaic.csv"), Path.Combine(folder, "jpsw.csv")];
            string[] searches = ["mosaic", "jpsw"];
            for (var i = 0; i < 2; i++)
            {
                var (code, _) = Run(
                    points,
                    "--orders",
                    "8",
                    "--ticks",
                    "100000",
                    "--search",
                    searches[i],
                    "--orders-out",
                    paths[i]
                );
                Assert.Equal(0, code);
            }

            var pairs = new string[2][];
            for (var i = 0; i < 2; i++)
            {
                var rows = File.ReadAllLines(paths[i]);
                Assert.Equal(Orders.Header, rows[0]);
                Assert.Equal(9, rows.Length);
                // order, unit, kind, movement, radius, from and goal: the first nine columns, by order (a row is
                // written as it ends). `points`' copy has no bodies: each unit walks the one kind of movement as a point.
                Assert.All(rows[1..], static r => Assert.Equal(["0", "0"], r.Split(',')[3..5]));
                pairs[i] =
                [
                    .. rows[1..]
                        .AsValueEnumerable()
                        .Select(static r => string.Join(',', r.Split(',')[..9]))
                        .OrderBy(static r =>
                            int.Parse(r.Split(',')[0], System.Globalization.CultureInfo.InvariantCulture)
                        ),
                ];
            }
            // Each goal at least 16 tiles from its start either way, the library bench's rule.
            foreach (var pair in pairs[0])
            {
                var n = pair.Split(',')
                    .AsValueEnumerable()
                    .Select(static w => int.Parse(w, System.Globalization.CultureInfo.InvariantCulture))
                    .ToArray();
                Assert.True(Math.Max(Math.Abs(n[5] - n[7]), Math.Abs(n[6] - n[8])) >= Orders.LeastApart * 1_000, pair);
            }
            Assert.Equal(pairs[0], pairs[1]);
        });
    }

    [Theory]
    [InlineData("--move", "1", "40,30.5")]
    [InlineData("--watch")]
    [InlineData("--edit", "1,1,2,2", "rock")]
    [InlineData("--place", "warehouse", "1,1")]
    [InlineData("--build", "42,32", "2")]
    public void A_run_with_orders_refuses_another_order_a_reload_an_edit_or_a_building_saying_why(params string[] words)
    {
        var (code, lines) = Run([GameDataFileTests.Folder, "--orders", "4", .. words]);

        Assert.Equal(1, code);
        Assert.Equal($"leave out {words[0]}.", Assert.Single(lines).Split(": ")[^1]);
    }

    [Fact]
    public void A_file_for_orders_without_orders_is_refused_with_the_usage()
    {
        Assert.Null(RunCommand.Options.Parse(["folder", "--orders-out", "a.csv"]));
    }

    [Fact]
    public void An_order_count_below_one_is_refused_with_the_usage()
    {
        Assert.Null(RunCommand.Options.Parse(["folder", "--orders", "0"]));
    }
#endif

    private static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
