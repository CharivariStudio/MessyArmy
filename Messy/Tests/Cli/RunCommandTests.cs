using Messy.Cli;
using Messy.Tests.Data;

namespace Messy.Tests.Cli;

/// <summary><c>run</c> (decision 157): the real data's start, headless, with each need's average every few ticks.</summary>
public sealed class RunCommandTests
{
    private static readonly string Assets = Path.Combine(GameDataFileTests.Root, "Messy", "Art");

    private static (int Code, string[] Lines) Run(params string[] args)
    {
        var output = new StringWriter();
        var code = RunCommand.Run(args, Assets, output);
        return (code, output.ToString().Replace("\r\n", "\n").TrimEnd().Split('\n'));
    }

    // A row of the table, its cells by the header's names: fixed widths, as the command writes them
    // (10 for the tick, the units and each need, right-aligned; 2 + 24 for each state, left-aligned).
    private static Dictionary<string, string> Row(string[] lines, long tick)
    {
        var header = lines
            .AsValueEnumerable()
            .First(static l => l.TrimStart().StartsWith("tick", StringComparison.Ordinal));
        // As many state columns as the data has states; the rest, 10 wide.
        var states = GameDataFileTests.Data.Ids<Loum.Authoring.StateEntry>().Length;
        var narrow = header.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length - states;
        var columns = new List<(string Name, int Start, int Width)>();
        for (var i = 0; i < narrow; i++)
            columns.Add((Cell(header, i * 10, 10), i * 10, 10));
        // Each state's column starts 2 after the one before ends, at its name: as wide as the next start allows.
        var names = header.Split(' ', StringSplitOptions.RemoveEmptyEntries)[narrow..];
        var starts = new int[names.Length + 1];
        var from = narrow * 10;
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
                return columns
                    .AsValueEnumerable()
                    .ToDictionary(
                        static c => c.Name,
                        c => Cell(line, c.Start, c.Width).Replace(" %", "%", StringComparison.Ordinal)
                    );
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
        // Hygiene loses 1 % every 10 s, exactly over each period whatever a unit's phase: 200 ticks.
        Assert.Equal("100.0%", Row(lines, 0)["hygiene"]);
        Assert.Equal("99.0%", Row(lines, 200)["hygiene"]);
        Assert.Equal("98.0%", Row(lines, 400)["hygiene"]);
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
    public void A_need_no_picked_unit_has_shows_a_dash()
    {
        // Goblins' heat renamed: of goblins and skeletons, no unit has heat (orcs and trolls do).
        var folder = Directory.CreateTempSubdirectory("messy-run-");
        try
        {
            var text = File.ReadAllText(Path.Combine(GameDataFileTests.Folder, "GD.yaml"))
                .Replace(
                    "heat: { start: 50, decay: { amount: 0.5, every: 10s } }       # TODO: rate; weather?",
                    "chill: { start: 50 }",
                    StringComparison.Ordinal
                );
            File.WriteAllText(Path.Combine(folder.FullName, "GD.yaml"), text);

            var (code, lines) = Run(folder.FullName, "--factions", "goblin,skeleton", "--ticks", "0");

            Assert.Equal(0, code);
            Assert.Equal("-", Row(lines, 0)["heat"]);
            Assert.Equal("50.0%", Row(lines, 0)["chill"]);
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
    public void Each_state_shows_its_units_per_level_none_before_the_first_tick()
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
        Assert.Equal("none 6", Row(lines, 0)["hunger_level"]); // no unit placed yet (decision 161)
        Assert.Equal("fed 6", Row(lines, 200)["hunger_level"]); // every hunger still above 50 %
    }

    [Fact]
    public void Events_prints_each_level_change_with_its_tick()
    {
        var (code, lines) = Run(GameDataFileTests.Folder, "--factions", "goblin,orc", "--ticks", "2", "--events");

        Assert.Equal(0, code);
        Assert.Contains("  tick 1  unit 1  hunger_level  none → fed", lines);
        Assert.Equal(
            6 * 6,
            lines.AsValueEnumerable().Count(static l => l.StartsWith("  tick 1  ", StringComparison.Ordinal))
        ); // 6 units, 6 states
    }

    [Fact]
    public void Without_events_no_change_is_printed()
    {
        var (_, lines) = Run(GameDataFileTests.Folder, "--factions", "goblin,orc", "--ticks", "2");

        Assert.DoesNotContain(lines, static l => l.StartsWith("  tick ", StringComparison.Ordinal));
    }
}
