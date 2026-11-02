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

    // A row of the table, its columns by the header's names.
    private static Dictionary<string, string> Row(string[] lines, long tick)
    {
        var header = lines
            .AsValueEnumerable()
            .First(line => line.TrimStart().StartsWith("tick", StringComparison.Ordinal));
        var names = header.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            var cells = line.Replace(" %", "%", StringComparison.Ordinal)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (
                cells.Length == names.Length
                && cells[0] == tick.ToString(System.Globalization.CultureInfo.InvariantCulture)
            )
            {
                return names
                    .AsValueEnumerable()
                    .Zip(cells)
                    .ToDictionary(static pair => pair.First, static pair => pair.Second);
            }
        }

        throw new InvalidOperationException($"No row for tick {tick}.");
    }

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
}
