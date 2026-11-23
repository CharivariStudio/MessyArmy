using System.Globalization;
using Loum.Core;
using Loum.TestSupport;
using Messy.Cli;
using Messy.Game;
using Messy.Tests.Data;

namespace Messy.Tests.Cli;

/// <summary>
/// <c>mosaic-maps</c> (#217; decision 478, mosaic#3's step 1): Messy's maps for the Mosaic library's tests, each with the
/// tables hashes the Mosaic gives the map a run starts on, which the library's frozen copy of the kernel it was ported
/// from must give.
/// </summary>
public sealed class MosaicMapsCommandTests : IDisposable
{
    private static readonly string Assets = Path.Combine(GameDataFileTests.Root, "Messy", "Art");

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("messy-mosaic-maps-test-");

    public void Dispose() => _folder.Delete(recursive: true);

    public static TheoryData<string[]> Refused =>
        [
            [],
            ["Messy/Data"],
            ["Messy/Data", "out", "more"],
        ];

    [Theory]
    [MemberData(nameof(Refused))]
    public void A_command_line_without_its_two_folders_is_refused_with_its_usage(string[] args)
    {
        var output = new StringWriter(CultureInfo.InvariantCulture);

        Assert.Equal(1, MosaicMapsCommand.Run(args, Assets, output));
        Assert.Equal(MosaicMapsCommand.Usage + Environment.NewLine, output.ToString());
    }

    [Fact]
    public void A_data_folder_that_isnt_there_or_doesnt_load_is_refused()
    {
        var output = new StringWriter(CultureInfo.InvariantCulture);
        var missing = Path.Combine(_folder.FullName, "none");
        var broken = Directory.CreateDirectory(Path.Combine(_folder.FullName, "broken")).FullName;
        File.WriteAllText(Path.Combine(broken, "map.yaml"), "map: { size: [\n");

        Assert.Equal(1, MosaicMapsCommand.Run([missing, _folder.FullName], Assets, output));
        Assert.Equal(1, MosaicMapsCommand.Run([broken, _folder.FullName], Assets, output));
        Assert.Equal(
            $"`{missing}` isn't a folder: {MosaicMapsCommand.Usage}{Environment.NewLine}`{broken}` doesn't load: run `check {broken}` for its errors.{Environment.NewLine}",
            output.ToString()
        );
        Assert.Empty(Directory.GetFiles(_folder.FullName, "*.map"));
    }

    [Fact]
    public void No_folder_to_write_the_maps_to_is_refused()
    {
        var output = new StringWriter(CultureInfo.InvariantCulture);

        Assert.Equal(1, MosaicMapsCommand.Run([GameDataFileTests.Folder, " "], Assets, output));
        Assert.Equal(
            $"No folder to write the maps to: {MosaicMapsCommand.Usage}{Environment.NewLine}",
            output.ToString()
        );
    }

    [Fact]
    public void A_seeds_map_holds_each_route_kinds_hash_of_the_map_its_run_starts_on()
    {
        var path = Path.Combine(_folder.FullName, "seed3.map");
        var rows = new List<string>();

        Assert.True(MosaicMapsCommand.Generated(GameDataFileTests.Data, 3, path, rows, TextWriter.Null));

        // The sim `run --seed 3` makes: the data's first factions, Messy's systems, the map's routes under the Mosaic.
        var data = GameDataFileTests.Data;
        var picks = RunCommand.Picks(data, null, TextWriter.Null)!; // !: the real data's start picks its factions
        using var sim = new Sim(3, data, MessyStart.Of(data, picks));
        var map = MessySystems.Add(sim, data);
        var routes = SimColumns.Maps(sim)[0];
        var lines = File.ReadAllLines(path);
        Assert.StartsWith("# Messy's generator, `run --seed 3`", lines[0], StringComparison.Ordinal);
        Assert.Equal(MosaicMapFile.Format, lines[1]);
        Assert.Equal($"size {map.Size} {map.Size}", lines[2]);
        var bodies = Array.IndexOf(lines, $"bodies {routes.Kinds}");
        var hashes = Array.IndexOf(lines, $"tables_hash {routes.Kinds}");
        Assert.True(bodies > 0 && hashes > bodies, "Its bodies and its hashes, a route kind each.");
        Assert.Equal(hashes + 1 + routes.Kinds, lines.Length);
        Assert.Equal(routes.Kinds, rows.Count);
        for (var kind = 0; kind < routes.Kinds; kind++)
        {
            Assert.EndsWith(
                string.Create(CultureInfo.InvariantCulture, $" {map.Terrains.Radius(kind)}"),
                lines[bodies + 1 + kind],
                StringComparison.Ordinal
            );
            var hash = routes.TablesHash(kind).ToString("x16", CultureInfo.InvariantCulture);
            Assert.Equal(hash, lines[hashes + 1 + kind]);
            Assert.EndsWith($" {hash} |", rows[kind], StringComparison.Ordinal);
        }
    }
}
