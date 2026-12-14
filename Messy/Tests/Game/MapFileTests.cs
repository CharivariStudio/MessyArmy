using System.Globalization;
using System.Text;
using Loum.Core;
using Messy.Cli;
using Messy.Content;
using Messy.Game;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>
/// A map read from a file in the Mosaic library's test format (decisions 487 to 490, <see cref="MessyMapFile"/>): its
/// terrains the file's costs, its kinds of movement and route kinds the data's, its objects the data's map objects with
/// the file's shapes and its masks Messy's own, and read-only.
/// </summary>
public sealed class MapFileTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("messy-map-file-test-");

    public void Dispose() => _folder.Delete(recursive: true);

    // A map file of `size` tiles a side, one movement, each tile's cost `cost` gives, and `rest` after its bodies.
    private static string Text(int size, Func<int, int, int> cost, string rest = Bare, int sizeY = -1)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"mosaic-map 1\nsize {size} {(sizeY < 0 ? size : sizeY)}\n");
        text.Append("sub_tiles 5\nmovements 1\n");
        for (var y = 0; y < (sizeY < 0 ? size : sizeY); y++)
        {
            for (var x = 0; x < size; x++)
                text.Append(CultureInfo.InvariantCulture, $"{cost(x, y)} ");
            text.Append('\n');
        }
        return text.Append("bodies 1\n0 0\n").Append(rest).ToString();
    }

    private const string Bare = "object_kinds 0\nmasks 0\nobjects 0\n";

    private static MessyMap Of(string text) =>
        MessyMapFile.Of(GameDataFileTests.Points, MosaicMapFile.Read(new StringReader(text)));

    private static MapFileException Refused(string text) => Assert.Throws<MapFileException>(() => Of(text));

    [Fact]
    public void A_seeds_map_read_from_its_file_writes_the_same_file_again()
    {
        var path = Path.Combine(_folder.FullName, "seed2.map");
        Assert.True(MosaicMapsCommand.Generated(GameDataFileTests.Data, 2, path, [], TextWriter.Null));
        var written = File.ReadAllText(path);

        var map = MessyMapFile.Read(GameDataFileTests.Data, path);
        var again = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        _ = MosaicMapFile.Write(
            again,
            "again",
            map.Size,
            map.Size,
            map.Terrains.Kinds,
            map.Costs(),
            map.Ground(),
            map.Masks(),
            map.MapObjects()
        );

        // Its costs, its route kinds and their hashes, its shapes, masks and objects: all but the title.
        static string Body(string text) => text[text.IndexOf('\n', StringComparison.Ordinal)..];
        Assert.Equal(Body(written), Body(again.ToString()));
        Assert.True(map.ReadOnly);
    }

    [Fact]
    public void Each_set_of_costs_is_the_datas_terrain_of_those_costs_at_its_place_else_made_up_after_them()
    {
        // Costs 1, 2, 3 and 0 a column each, over and over: grass and dirt the data's, 3 none of its terrains'.
        var map = Of(Text(8, static (x, _) => x % 4 == 3 ? 0 : (x % 4) + 1));

        // The data's terrains first, in its order, as a presenter numbers them (#383); the made-up one after them. The
        // tile no kind crosses is the first of the data's terrains no kind crosses.
        var own = MessyTerrains.Of(GameDataFileTests.Points);
        var byFoot = map.Terrains.Kind(MessyTerrains.Walk);
        var closed = ValueEnumerable.Range(0, own.Count).First(place => own.Cost(byFoot, place) == 0);
        Assert.Equal([.. own.Keys, "cost_3"], map.Terrains.Keys);
        Assert.Equal(
            [own.Place("grass"), own.Place("dirt"), own.Count, closed],
            ValueEnumerable.Range(0, 4).Select(x => map.At(x, 5)).ToArray()
        );
        Assert.Equal([1, 2, 3, 0], ValueEnumerable.Range(0, 4).Select(x => map.Cost(byFoot, x, 5)).ToArray());
        Assert.Equal(own.Kinds, map.Terrains.Kinds);
    }

    // Seed 1's map file as lines, the place of its `masks` line, and its first listed mask's words.
    private string[] SeedLines(out int head, out string[] first)
    {
        var path = Path.Combine(_folder.FullName, "seed1.map");
        Assert.True(MosaicMapsCommand.Generated(GameDataFileTests.Data, 1, path, [], TextWriter.Null));
        var lines = File.ReadAllLines(path);
        head = Array.FindIndex(lines, static l => l.StartsWith("masks ", StringComparison.Ordinal));
        first = lines[head + 1].Split(' ');
        return lines;
    }

    private static MapFileException RefusedWithBodies(string[] lines) =>
        Assert.Throws<MapFileException>(() =>
            MessyMapFile.Of(GameDataFileTests.Data, MosaicMapFile.Read(new StringReader(string.Join('\n', lines))))
        );

    [Fact]
    public void A_file_mask_the_files_shapes_dont_give_is_refused_at_its_line()
    {
        var lines = SeedLines(out var head, out var first);
        lines[head + 1] = $"{first[0]} {first[1]} {ulong.Parse(first[2], CultureInfo.InvariantCulture) ^ 1}";

        var error = RefusedWithBodies(lines);

        Assert.Equal(head + 2, error.Line);
        Assert.StartsWith($"tile ({first[0]}, {first[1]}) has mask ", error.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_lacking_a_mask_its_shapes_give_is_refused_at_its_masks_line()
    {
        var lines = SeedLines(out var head, out var first);
        string[] lacking = [.. lines[..(head + 1)], .. lines[(head + 2)..]];
        var count = int.Parse(lines[head]["masks ".Length..], CultureInfo.InvariantCulture);
        lacking[head] = $"masks {count - 1}";

        var error = RefusedWithBodies(lacking);

        Assert.Equal(head + 1, error.Line);
        Assert.StartsWith(
            $"tile ({first[0]}, {first[1]}) has mask 0 in the file",
            error.Reason,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_map_not_square_is_refused_at_its_size_line()
    {
        var error = Refused(Text(4, static (_, _) => 1, sizeY: 3));

        Assert.Equal((2, "a map of 4 by 3 tiles: Messy's map is square (decision 490)"), (error.Line, error.Reason));
    }

    [Fact]
    public void A_map_past_messys_largest_is_refused_at_its_size_line()
    {
        var costs = new StringBuilder().Insert(0, "1 ", 2_049 * 2_049).ToString();

        var error = Refused($"mosaic-map 1\nsize 2049 2049\nsub_tiles 5\nmovements 1\n{costs}\nbodies 1 0 0\n{Bare}");

        Assert.Equal(
            (2, "a map of 2049 tiles a side: Messy plays at most 2048 (decision 490)"),
            (error.Line, error.Reason)
        );
    }

    [Fact]
    public void More_terrains_than_a_map_tells_apart_the_datas_and_made_up_ones_together_make_no_terrains()
    {
        // Two kinds of movement, so a tile has up to 256 × 256 sets. The first 255 tiles hold `b`'s costs, swim 1, and
        // 254 made-up sets, MaxCount terrains with `a`; a 256th tile's made-up set is one past it, refused.
        var two = new MessyTerrains([("a", [("walk", 1)]), ("b", [("swim", 1)])], ["walk", "swim"]);
        static byte[] Costs(int tiles)
        {
            var costs = new byte[2 * tiles];
            for (var tile = 0; tile < tiles; tile++)
                (costs[tile], costs[tiles + tile]) = ((byte)(tile % 256), (byte)(tile / 256));
            return costs;
        }

        Assert.Null(two.OfCosts(Costs(MessyTerrains.MaxCount), MessyTerrains.MaxCount, out _));
        var kept = two.OfCosts(Costs(MessyTerrains.MaxCount - 1), MessyTerrains.MaxCount - 1, out var places);
        Assert.Equal(MessyTerrains.MaxCount, kept?.Count);
        // The first made-up set after the data's two, `b`'s at its own place.
        Assert.Equal((2, 1), ((int)places[0], (int)places[1]));
    }

    [Fact]
    public void A_map_not_read_from_a_file_is_refused_by_the_door_for_one()
    {
        using var sim = new Sim(1, GameDataFileTests.Points, SimStart.Empty, 1);

        var error = Assert.Throws<ArgumentException>(() =>
            MessySystems.Add(sim, GameDataFileTests.Points, Search.Mosaic, MovementTests.Grid(8))
        );

        Assert.Equal("map", error.ParamName);
    }

    [Fact]
    public void A_file_with_more_object_kinds_than_the_data_has_map_objects_is_refused_at_its_object_kinds_line()
    {
        var kinds = GameDataFileTests.Points.Ids<MapObjectEntry>().Length + 1;
        var rest = $"object_kinds {kinds}\n{new StringBuilder().Insert(0, "0\n", kinds)}masks 0\nobjects 0\n";

        var error = Refused(Text(4, static (_, _) => 1, rest));

        Assert.Equal(11, error.Line);
        Assert.StartsWith(
            $"{kinds} object kinds, where the data has {kinds - 1} map objects",
            error.Reason,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_presenters_game_plays_the_map_a_file_holds_when_given_one()
    {
        var path = Path.Combine(_folder.FullName, "seed3.map");
        Assert.True(MosaicMapsCommand.Generated(GameDataFileTests.Data, 3, path, [], TextWriter.Null));

        var read = MessyGame.New(GameDataFileTests.Data, 1, "mosaic", path, Factions.Goblin, Factions.Orc);
        using var sim = read.Sim;

        Assert.True(read.Map.ReadOnly);
        Assert.Equal(MessyMapFile.Read(GameDataFileTests.Data, path).Tiles.ToArray(), read.Map.Tiles.ToArray());
    }

    [Fact]
    public void A_presenters_game_plays_the_seeds_map_when_given_no_file()
    {
        var seeded = MessyGame.New(GameDataFileTests.Data, 1, "mosaic", (string?)null, Factions.Goblin, Factions.Orc);
        using var sim = seeded.Sim;

        Assert.False(seeded.Map.ReadOnly);
    }

    [Fact]
    public void A_presenters_map_that_names_no_file_is_refused_saying_what_to_write()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            MessyGame.New(GameDataFileTests.Data, 1, "mosaic", "", Factions.Goblin, Factions.Orc)
        );

        Assert.Equal("map", error.ParamName);
        Assert.StartsWith("`--map` names no file", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_SetTerrain_on_a_map_read_from_a_file_is_rejected_and_changes_nothing()
    {
        var map = Of(Text(64, static (_, _) => 1));
        using var sim = MovementTests.New(out var made, map: map);
        var look = MovementTests.Look.On(sim);
        var before = made.Tiles.ToArray();

        sim.Send(0, SetTerrain.Of(GameDataFileTests.Points, Terrains.Rock, 0, 0, 2, 2));
        sim.Step();

        Assert.Same(map, made);
        Assert.Equal([new CommandRejected(0, 1, (int)TerrainRefusal.ReadOnlyMap)], look.Rejected);
        Assert.Equal(before, made.Tiles.ToArray());
        Assert.Equal(0L, made.Edits);
    }
}
