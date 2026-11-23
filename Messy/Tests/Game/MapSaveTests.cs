using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Messy.Content;
using Messy.Game;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>
/// A save holds the map (decisions 438 and 449): every tile's terrain by key and each map object placed on it, as two
/// tables the map's system saves, read before the systems are set up, so a load, a hot reload and a change of the
/// generator keep what was edited in play; a save of format 4, from before, gets its map from the seed.
/// </summary>
public sealed class MapSaveTests
{
    private const string GridRow = MessyMapSave.GridRow;
    private const string PlacedRow = MessyMapSave.PlacedRow;

    // The real data with its units as points (#213), as MovementTests', under either search.
    private static GameData Data => GameDataFileTests.Points;

    // On the sim's thread: an await would come back on another, which the sim refuses.
    private static void Write(Sim sim, string path)
    {
        using var capture = sim.Capture();
        capture.WriteAsync(path).GetAwaiter().GetResult();
    }

    // In a folder of its own, deleted after.
    private static void InFolder(Action<string> use)
    {
        var folder = Directory.CreateTempSubdirectory("messy-map-save-");
        try
        {
            use(folder.FullName);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // The first tile of `terrain` on `map`, row by row.
    private static (int X, int Y) FirstOf(MessyMap map, string terrain)
    {
        var place = map.Terrains.Place(terrain);
        var at = map.Tiles.IndexOf((byte)place);
        Assert.True(at >= 0, $"No {terrain} on the map.");
        return (at % map.Size, at / map.Size);
    }

    // Seed 1's units walking to the corners on the generated map, under `search`, edited on tick 3: a wall of rock
    // across the map's middle, which changes what tiles cost, and the first water tile turned to rock, which changes
    // no cost of a kind in use (#142's first comment). Played 40 ticks.
    private static Sim Edited(int threads, Search search, out MessyMap map, out (int X, int Y) water)
    {
        var sim = MovementTests.New(out map, threads: threads, search: search);
        water = FirstOf(map, "water");
        MovementTests.Send(sim, MovementTests.Ids(sim), 0);
        MovementTests.Steps(sim, 2);
        sim.Send(0, SetTerrain.Of(Data, Terrains.Rock, 10, 30, 40, 1));
        sim.Send(0, SetTerrain.Of(Data, Terrains.Rock, water.X, water.Y, 1, 1));
        MovementTests.Steps(sim, 38);
        return sim;
    }

    // `path` loaded on `data` with `check` under `search`, and the map the load made.
    private static (SimLoad Load, MessyMap? Map) Loaded(string path, GameData data, SaveCheck check, Search search)
    {
        MessyMap? map = null;
        var load = Sim.Load(path, data, check, sim => map = MessySystems.Add(sim, data, search), threads: 1);
        return (load, map);
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Mosaic2)]
    [InlineData(Search.Jpsw)]
    public void An_edited_map_is_saved_and_loaded_back_as_it_was_even_where_no_cost_changed(Search search)
    {
        // #142's first comment: water to rock leaves the Mosaic's tables as they were, and JPSW hashes none, so both
        // loaded such a save silently onto the unedited map. Now the grid is the save's, under either search.
        using var played = Edited(1, search, out var map, out var water);
        Assert.Equal(map.Terrains.Place("rock"), map.At(water.X, water.Y));
        InFolder(folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            Write(played, path);

            var (load, loaded) = Loaded(path, Data, SaveCheck.Strict, search);

            using var sim = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");
            Assert.Equal(map.Tiles.ToArray(), loaded!.Tiles.ToArray()); // !: the load added the systems
            Assert.Equal(map.Placed.ToArray(), loaded.Placed.ToArray());
            Assert.Equal(played.Checksum(), sim.Checksum());
        });
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Mosaic2)]
    [InlineData(Search.Jpsw)]
    public void A_sim_saved_after_an_edit_continues_as_if_never_saved(Search search)
    {
        // Decision 449, with decision 450: the edit's tiles, its routes' tables and the ways on asked before it all
        // come back, so the loaded sim keeps up with the one never saved, every column and the checksum, tick by tick.
        Assert.Empty(
            SaveKit.Continuation(
                Data,
                threads => Edited(threads, search, out _, out _),
                loaded => MessySystems.Add(loaded, Data, search),
                ticks: 200
            )
        );
    }

    [Fact]
    public void A_sim_saved_on_the_tick_after_an_edit_with_ways_on_asked_before_it_continues_as_if_never_saved()
    {
        // Decision 450: the walkers' ways on asked before the edit and due after it, asked again of the edited map,
        // due on their ticks; a save between the edit and their ticks loads to the same run.
        static Sim Played(int threads)
        {
            var sim = MovementTests.New(threads: threads);
            MovementTests.Send(sim, MovementTests.Ids(sim), 0);
            sim.Step(); // the orders, their first waypoints due the delay later
            sim.Send(0, SetTerrain.Of(Data, Terrains.Rock, 10, 30, 40, 1));
            sim.Step(); // the edit: what was asked is asked again
            Assert.True(SimColumns.MapEdits(sim).AskedAgain > 0, "No way on was in flight at the edit.");
            return sim;
        }

        Assert.Empty(SaveKit.Continuation(Data, Played, static loaded => MessySystems.Add(loaded, Data), ticks: 100));
    }

#if LOUM_NAMES
    [Fact]
    public void A_dev_load_under_the_other_search_keeps_the_edit_and_warns_of_the_route_tables()
    {
        using var played = Edited(1, Search.Mosaic, out var map, out _);
        InFolder(folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            Write(played, path);

            var (refused, _) = Loaded(path, Data, SaveCheck.Strict, Search.Jpsw);
            var (load, loaded) = Loaded(path, Data, SaveCheck.Dev, Search.Jpsw);

            Assert.Equal(SaveRefusal.MapTablesMismatch, refused.Refusal);
            refused.Sim?.Dispose();
            using var sim = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");
            Assert.Equal(map.Tiles.ToArray(), loaded!.Tiles.ToArray()); // !: the load added the systems
            Assert.Contains(load.Report, static n => n is { Item: LoadItem.MapTables, Change: LoadChange.Remapped });
        });
    }

    [Fact]
    public void A_hot_reload_keeps_an_edit()
    {
        using var played = Edited(1, Search.Mosaic, out var map, out var water);
        MessyMap? reloaded = null;

        var load = played.Reload(Data, sim => reloaded = MessySystems.Add(sim, Data));

        using var sim = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");
        Assert.Equal(map.Tiles.ToArray(), reloaded!.Tiles.ToArray()); // !: the reload added the systems
        Assert.Equal(reloaded.Terrains.Place("rock"), reloaded.At(water.X, water.Y));
    }

    [Fact]
    public void A_terrain_gone_from_the_data_becomes_the_first_on_a_dev_load_and_refuses_a_tolerant_one()
    {
        // Decision 449: a tile's terrain gone is the data's first terrain, its place 0 (dirt: entries are in ordinal
        // order, decision 70), with a warning naming it and how many tiles; a tolerant load refuses, as for a template.
        var withLava = GameDataFileTests.EditedPoints(
            "map.yaml",
            static text =>
                text.Replace(
                    "    rock:  { look: { name: Rock },  cost: {} }",
                    "    rock:  { look: { name: Rock },  cost: {} }\n    lava:  { look: { name: Lava },  cost: { walk: 9 } }",
                    StringComparison.Ordinal
                )
        );
        var start = MessyStart.Of(
            withLava,
            new HashSet<Id<FactionEntry>> { withLava.Id(Factions.Goblin), withLava.Id(Factions.Orc) }
        );
        using var played = SimColumns.NewSplit(1, withLava, start, 1, rowsPerWorker: 4, pathWorkers: 0);
        var made = MessySystems.Add(played, withLava);
        played.Send(0, new SetTerrain(2, 2, 3, 4, withLava.Find<TerrainEntry>("lava").AsRef));
        played.Step();
        Assert.Equal(made.Terrains.Place("lava"), made.At(2, 2));
        InFolder(folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            Write(played, path);

            var (tolerant, _) = Loaded(path, Data, SaveCheck.Tolerant, Search.Mosaic);
            var (dev, loaded) = Loaded(path, Data, SaveCheck.Dev, Search.Mosaic);

            Assert.Equal(
                (SaveRefusal.KeyRemoved, "terrains.lava", GridRow),
                (tolerant.Refusal, tolerant.Subject, tolerant.Field)
            );
            using var after = dev.Sim ?? throw new InvalidOperationException($"Refused: {dev.Refusal} {dev.Subject}");
            Assert.Equal(0, loaded!.At(2, 2)); // !: the load added the systems
            Assert.Equal("dirt", loaded.Terrains.Keys[0]);
            Assert.Contains(
                new LoadNote(LoadChange.Dropped, LoadItem.TableRows, "terrains.lava", GridRow, 12),
                dev.Report
            );
            Assert.Equal(made.Size, loaded.Size);
        });
    }
#endif

    [Fact]
    public void A_save_from_before_the_grid_was_saved_loads_its_map_from_the_seed()
    {
        // #142's plan: a save of format 4 holds no table, so the map's system makes the map from the seed, as m1 did,
        // the edit lost, and the load says each table is new.
        using var played = Edited(1, Search.Mosaic, out var map, out var water);
        using var fresh = MovementTests.New(out var seeded);
        InFolder(folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            var older = Path.Combine(folder, "older.sav");
            Write(played, path);
            SaveKit.Older(path, older);

            var (load, loaded) = Loaded(older, Data, SaveCheck.Tolerant, Search.Mosaic);

            using var sim = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");
            var dump = new StringWriter();
            Assert.Equal(0, SaveCommand.Run(["dump", older], dump, TextWriter.Null));
            Assert.StartsWith("save format 4\n", dump.ToString().ReplaceLineEndings("\n"), StringComparison.Ordinal);
            Assert.Equal(seeded.Tiles.ToArray(), loaded!.Tiles.ToArray()); // !: the load added the systems
            Assert.NotEqual(map.At(water.X, water.Y), loaded.At(water.X, water.Y));
            Assert.Contains(new LoadNote(LoadChange.New, LoadItem.Table, GridRow), load.Report);
            Assert.Contains(new LoadNote(LoadChange.New, LoadItem.Table, PlacedRow), load.Report);
        });
    }

    [Fact]
    public void A_grid_that_isnt_a_square_of_its_side_is_refused_by_the_map_with_its_reason()
    {
        using var played = Edited(1, Search.Mosaic, out _, out _);
        InFolder(folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            var forged = Path.Combine(folder, "forged.sav");
            Write(played, path);
            SaveKit.TableLaidOut(path, forged, GridRow, 32); // 4,096 tiles said to be 32 a line: no square
            SaveKit.TableLaidOut(path, Path.Combine(folder, "cut.sav"), GridRow, 3); // nor whole lines: not a save
            Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(Path.Combine(folder, "cut.sav")).Refusal);

            var (load, _) = Loaded(forged, Data, SaveCheck.Strict, Search.Mosaic);

            Assert.Equal(
                (SaveRefusal.SystemRefused, "Messy.Game.Mapping", nameof(MapRefusal.GridShape)),
                (load.Refusal, load.Subject, load.Field)
            );
            Assert.Null(load.Sim);
        });
    }

    [Fact]
    public void Rows_unlike_their_hash_are_refused_as_corrupt()
    {
        using var played = Edited(1, Search.Mosaic, out _, out _);
        InFolder(folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            var stale = Path.Combine(folder, "stale.sav");
            Write(played, path);
            // A tile's terrain moved to another, the hash left as it was.
            SaveKit.TableRewritten(
                path,
                stale,
                GridRow,
                static rows => rows[0] = rows[0] == 1 ? (byte)2 : (byte)1,
                keepHash: true
            );

            Assert.Null(Loaded(path, Data, SaveCheck.Strict, Search.Mosaic).Load.Refusal);
            Assert.Equal(SaveRefusal.BlockCorrupt, Loaded(stale, Data, SaveCheck.Strict, Search.Mosaic).Load.Refusal);
        });
    }

    [Fact]
    public void A_tile_of_no_terrain_is_refused_as_corrupt_on_the_same_data_and_across_an_edit()
    {
        // No build writes none in a table (decision 449): a forged one, whatever load reads it.
        using var played = Edited(1, Search.Mosaic, out _, out _);
        var edited = GameDataFileTests.EditedPoints(
            "map.yaml",
            static text => text.Replace("{ name: Dirt }", "{ name: Mud }", StringComparison.Ordinal)
        );
        InFolder(folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            var none = Path.Combine(folder, "none.sav");
            Write(played, path);
            SaveKit.TableRewritten(path, none, GridRow, static rows => rows.AsSpan(0, 4).Clear());

            Assert.Equal(SaveRefusal.BlockCorrupt, Loaded(none, Data, SaveCheck.Strict, Search.Mosaic).Load.Refusal);
            Assert.Equal(
                SaveRefusal.BlockCorrupt,
                Loaded(none, edited, SaveCheck.Tolerant, Search.Mosaic).Load.Refusal
            );
        });
    }

    [Fact]
    public void Save_info_says_the_grid_and_save_dump_prints_it_a_row_a_line()
    {
        using var played = Edited(1, Search.Mosaic, out var map, out _);
        InFolder(folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            Write(played, path);

            var info = SaveInfo.Read(path);
            var dump = new StringWriter();
            Assert.Equal(0, SaveCommand.Run(["dump", path], dump, TextWriter.Null));

            var grid = Assert.Single(info.Tables, static t => t.Name == GridRow);
            Assert.Equal((map.Size, (long)map.Size * map.Size), (grid.Width, grid.Rows));
            Assert.Equal(map.Placed.Length, Assert.Single(info.Tables, static t => t.Name == PlacedRow).Rows);
            var lines = dump.ToString().Split('\n');
            var at = Array.FindIndex(lines, static l => l.StartsWith($"table {GridRow}:", StringComparison.Ordinal));
            Assert.True(at >= 0, "No grid in the dump.");
            Assert.Equal(
                $"table {GridRow}: {map.Size * map.Size} rows, {map.Size} a line, hash {grid.Hash:x16}",
                lines[at]
            );
            var row = lines[at + 31].Split(' ', StringSplitOptions.RemoveEmptyEntries); // row 30, the wall's
            Assert.Equal(["30:", .. Row(map, 30)], row);
            var said = new StringWriter();
            Assert.Equal(0, SaveCommand.Run(["info", path], said, TextWriter.Null));
            var told = said.ToString().Split('\n', StringSplitOptions.TrimEntries);
            Assert.Contains($"table {PlacedRow}: {map.Placed.Length} rows, hash {info.Tables[0].Hash:x16}", told);
            Assert.Contains($"table {GridRow}: {map.Size} x {map.Size}, hash {grid.Hash:x16}", told);
        });
    }

    // Row `y` of `map` as the dump prints it: each tile's terrain by its key.
    private static string[] Row(MessyMap map, int y)
    {
        var keys = new string[map.Size];
        for (var x = 0; x < map.Size; x++)
            keys[x] = $"terrains.{map.Terrains.Keys[map.At(x, y)]}";
        return keys;
    }
}
