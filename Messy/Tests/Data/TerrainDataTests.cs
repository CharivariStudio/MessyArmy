using Loum.Authoring;
using Messy.Content;
using Messy.Game;
using Messy.Game.Traits;
using Messy.Tests.Game;

namespace Messy.Tests.Data;

/// <summary>
/// Terrains in the data (decision 425): the <c>terrains:</c> section and its costs by kind of movement, a unit's
/// <c>moves</c>, and what <c>check</c> says of them.
/// </summary>
public sealed class TerrainDataTests
{
    private static GameData Data => GameDataFileTests.Data;

    // The smallest data with terrains and a unit that walks, the lines a test changes each on its own.
    private const string Small = """
        sim: { ticks_per_second: 20 }
        start: { factions: 1 }
        map: { size: 8, sub_tiles: 5 }
        terrains:
          types:
            grass: { cost: { walk: 1 } }
            dirt: { cost: { walk: 2 } }
            water: { cost: {} }
            rock: { cost: {} }
        families: { types: { folk: { traits: {} } } }
        factions: { types: { band: { is: folk, recruits: { walker: 1 }, traits: {} } } }
        units:
          traits: { placed: {} }   # it stands on the map (decision 508), as the data's units do
          types:
            walker: { is: band, traits: { mobile: { speed: 2.5 } } }
        """;

    private static DataLoad Load(string old, string written)
    {
        Assert.Contains(old, Small, StringComparison.Ordinal);
        return MovementTests.LoadText(Small.Replace(old, written, StringComparison.Ordinal));
    }

    private static Diagnostic[] Of(DataLoad load, Severity severity) =>
        load.Diagnostics.AsValueEnumerable().Where(d => d.Severity == severity).ToArray();

    [Fact]
    public void The_real_data_has_the_four_terrains_with_what_each_costs_a_walker()
    {
        (string, long)[] Cost(EntryKey<TerrainEntry> terrain) => Data.Entry(Data.Id(terrain)).Cost.Items.ToArray();

        Assert.Equal(
            ["dirt", "grass", "rock", "water"],
            Data.Ids<TerrainEntry>().ToArray().AsValueEnumerable().Select(static id => Data.Key(id)).ToArray()
        );
        Assert.Equal([("walk", 1L)], Cost(Terrains.Grass));
        Assert.Equal([("walk", 2L)], Cost(Terrains.Dirt));
        Assert.Empty(Cost(Terrains.Water));
        Assert.Empty(Cost(Terrains.Rock));
    }

    [Fact]
    public void The_real_datas_units_walk_without_saying_so()
    {
        foreach (var unit in Data.Entries<UnitEntry>())
        {
            Assert.True(unit.Traits.TryGet<MobileData>(out var mobile));
            Assert.Null(mobile.Moves); // `walk` when it doesn't say
        }
        Assert.Equal(["walk"], MessyTerrains.Of(Data).Moves);
    }

    [Fact]
    public void The_small_data_loads_with_nothing_to_say()
    {
        var load = MovementTests.LoadText(Small);

        Assert.NotNull(load.Data);
        Assert.Empty(Of(load, Severity.Error));
        Assert.Empty(Of(load, Severity.Warning));
    }

    [Fact]
    public void A_unit_says_how_it_moves_and_walks_when_it_doesnt()
    {
        var load = MovementTests.LoadText(
            Small
                .Replace("water: { cost: {} }", "water: { cost: { swim: 2 } }", StringComparison.Ordinal)
                .Replace(
                    "walker: { is: band, traits: { mobile: { speed: 2.5 } } }",
                    "walker: { is: band, traits: { mobile: { speed: 2.5 } } }\n    swimmer: { is: band, traits: { mobile: { speed: 1, moves: swim } } }",
                    StringComparison.Ordinal
                )
        );

        var data = load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
        Assert.Empty(Of(load, Severity.Warning));
        Assert.True(data.Entry(data.Find<UnitEntry>("swimmer")).Traits.TryGet<MobileData>(out var swimmer));
        Assert.True(data.Entry(data.Find<UnitEntry>("walker")).Traits.TryGet<MobileData>(out var walker));
        Assert.Equal(("swim", null), (swimmer.Moves, walker.Moves));
        var terrains = MessyTerrains.Of(data);
        Assert.Equal(["swim", "walk"], terrains.Moves);
        Assert.True(terrains.Used(terrains.Kind("swim")) && terrains.Used(terrains.Kind("walk")));
        Assert.Equal(2, terrains.Cost(terrains.Kind("swim"), terrains.Place("water")));
        Assert.Equal(0, terrains.Cost(terrains.Kind("walk"), terrains.Place("water")));
        Assert.Equal(0, terrains.Cost(terrains.Kind("swim"), terrains.Place("grass")));
    }

    [Fact]
    public void A_unit_that_writes_only_its_speed_takes_its_moves_from_its_sections_block()
    {
        // Decision 292: what a level writes itself wins, field by field, a name as any other field.
        var load = MovementTests.LoadText(
            Small
                .Replace("water: { cost: {} }", "water: { cost: { swim: 2 } }", StringComparison.Ordinal)
                .Replace(
                    "units:\n  traits: { placed: {} }",
                    "units:\n  traits: { placed: {}, mobile: { speed: 2.5, moves: swim } }",
                    StringComparison.Ordinal
                )
                .Replace("mobile: { speed: 2.5 } } }", "mobile: { speed: 1 } } }", StringComparison.Ordinal)
        );

        var data = load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
        Assert.True(data.Entry(data.Find<UnitEntry>("walker")).Traits.TryGet<MobileData>(out var mobile));
        Assert.Equal((50L, "swim"), (mobile.Speed, mobile.Moves)); // its own speed, 1 tile a second, the block's kind
    }

    [Fact]
    public void A_moves_no_terrain_lists_is_an_error_at_the_units_traits()
    {
        var load = Load("mobile: { speed: 2.5 }", "mobile: { speed: 2.5, moves: fly }");

        Assert.Null(load.Data);
        var error = Assert.Single(Of(load, Severity.Error));
        Assert.StartsWith(
            "`walker` moves by `fly`, which no terrain lists in its `cost`: it could cross nothing.",
            error.Message,
            StringComparison.Ordinal
        );
        Assert.Equal(15, error.Range.Line); // the walker's line
    }

    // Decision 508: a unit walks from where it stands, which `placed` alone gives: `mobile` without it is refused.
    [Fact]
    public void A_mobile_unit_that_isnt_placed_is_an_error_at_its_traits()
    {
        var load = Load("traits: { placed: {} }", "traits: {}");

        Assert.Null(load.Data);
        var error = Assert.Single(Of(load, Severity.Error));
        Assert.StartsWith("`walker` is `mobile` but not `placed`", error.Message, StringComparison.Ordinal);
        Assert.Equal(15, error.Range.Line); // the walker's line
    }

    [Fact]
    public void A_unit_that_doesnt_say_how_it_moves_when_no_terrain_lists_walk_is_an_error()
    {
        var load = MovementTests.LoadText(
            Small
                .Replace("cost: { walk: 1 }", "cost: { roll: 1 }", StringComparison.Ordinal)
                .Replace("cost: { walk: 2 }", "cost: { roll: 2 }", StringComparison.Ordinal)
        );

        Assert.Null(load.Data);
        var error = Assert.Single(Of(load, Severity.Error));
        Assert.StartsWith(
            "`walker` moves by `walk`, as a `mobile` unit that doesn't say `moves`, which no terrain lists",
            error.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_kind_of_movement_no_unit_moves_by_is_a_warning_at_each_cost_that_lists_it()
    {
        var load = MovementTests.LoadText(
            Small
                .Replace("water: { cost: {} }", "water: { cost: { swim: 2 } }", StringComparison.Ordinal)
                .Replace(
                    "dirt: { cost: { walk: 2 } }",
                    "dirt: { cost: { walk: 2, swim: 9 } }",
                    StringComparison.Ordinal
                )
        );

        Assert.NotNull(load.Data); // usable: a Release build's to refuse (decision 307)
        Assert.Empty(Of(load, Severity.Error));
        Assert.Equal(
            [
                (7, "No unit moves by `swim` (a `mobile` unit's `moves`): `dirt`'s cost for it is never read."),
                (8, "No unit moves by `swim` (a `mobile` unit's `moves`): `water`'s cost for it is never read."),
            ],
            Of(load, Severity.Warning).AsValueEnumerable().Select(static w => (w.Range.Line, w.Message)).ToArray()
        );
        // No grid is kept for it, and nothing moves by it.
        var terrains = MessyTerrains.Of(load.Data!); // !: asserted
        Assert.False(terrains.Used(terrains.Kind("swim")));
    }

    [Fact]
    public void Kinds_of_movement_no_unit_moves_by_make_no_routes_however_many_the_terrains_list()
    {
        // Decision 474: the map's routes hold tables for each pair of a kind of movement and a body the units use, not
        // for each kind the terrains list: 17 kinds listed and one walked is one set of routes, the rest warnings.
        var kinds = ValueEnumerable
            .Range(1, Loum.Core.Map.MaxKinds)
            .Select(static k => $"k{k:00}: 1")
            .JoinToString(", ");
        var load = MovementTests.LoadText(
            Small.Replace(
                "dirt: { cost: { walk: 2 } }",
                $"dirt: {{ cost: {{ walk: 2, {kinds} }} }}",
                StringComparison.Ordinal
            )
        );

        Assert.NotNull(load.Data);
        Assert.Empty(Of(load, Severity.Error));
        Assert.Equal(Loum.Core.Map.MaxKinds, Of(load, Severity.Warning).Length);
        Assert.Equal(["1 kind of movement for routes: walk (point)."], load.Notes);
        var terrains = MessyTerrains.Of(load.Data!); // !: asserted
        Assert.Equal(17, terrains.Moves.Count);
        Assert.Equal(1, terrains.Kinds);
    }

    [Theory]
    [InlineData("grass: { cost: { walk: 1 } }")]
    [InlineData("water: { cost: {} }")]
    public void A_terrain_the_maps_generator_gives_tiles_that_the_data_lacks_is_an_error(string line)
    {
        var key = line[..line.IndexOf(':', StringComparison.Ordinal)];
        var load = Load(line, "moss: { cost: { walk: 1 } }");

        Assert.Null(load.Data);
        var error = Assert.Single(Of(load, Severity.Error));
        Assert.Equal(
            $"The map's generator gives tiles `{key}` (decision 412), which `terrains:` doesn't have: add `{key}`.",
            error.Message
        );
        Assert.Equal(7, error.Range.Line); // said once, at the section's first terrain by key, `dirt`
    }

    [Theory]
    [InlineData("0", "`walk` is 0: it's between 1 and 255.")]
    [InlineData("256", "`walk` is 256: it's between 1 and 255.")]
    [InlineData("-1", "`walk` is -1: it's between 1 and 255.")]
    [InlineData("1.5", "`walk` is 1.5: write a whole number.")]
    public void A_cost_is_a_whole_number_from_1_to_255(string cost, string message)
    {
        var load = Load("dirt: { cost: { walk: 2 } }", $"dirt: {{ cost: {{ walk: {cost} }} }}");

        Assert.Null(load.Data);
        Assert.Equal(message, Assert.Single(Of(load, Severity.Error)).Message);
    }

    [Fact]
    public void A_terrain_says_its_cost_even_when_nothing_crosses_it()
    {
        var load = Load("rock: { cost: {} }", "rock: {}");

        Assert.Null(load.Data);
        Assert.Contains(Of(load, Severity.Error), static d => d.Message.Contains("`cost`", StringComparison.Ordinal));
    }

    [Fact]
    public void The_largest_cost_is_taken()
    {
        var load = Load("dirt: { cost: { walk: 2 } }", "dirt: { cost: { walk: 255 } }");

        var terrains = MessyTerrains.Of(
            load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics))
        );
        Assert.Equal(255, terrains.Cost(terrains.Kind("walk"), terrains.Place("dirt")));
    }

    [Fact]
    public void More_terrains_than_a_tile_tells_apart_is_an_error()
    {
        var many = string.Join(
            "\n    ",
            ValueEnumerable.Range(0, 253).Select(static i => $"t{i}: {{ cost: {{ walk: 1 }} }}").ToArray()
        );
        var load = Load("rock: { cost: {} }", "rock: { cost: {} }\n    " + many);

        Assert.Null(load.Data);
        var error = Assert.Single(Of(load, Severity.Error));
        Assert.Equal("`terrains:` has 257 entries: a map tells at most 256 apart.", error.Message);
    }

    [Fact]
    public void A_table_refuses_a_cost_the_datas_check_would()
    {
        // What `check` refuses of the data first: a table made by hand says it too.
        foreach (var cost in new[] { 0L, -3, 256 })
        {
            var error = Assert.Throws<ArgumentException>(() =>
                new MessyTerrains([("mud", [("walk", cost)])], ["walk"])
            );
            Assert.StartsWith($"`mud` costs `walk` {cost} to cross: a cost is 1 to 255", error.Message);
        }
    }

    // A system that only keeps its stream: what a map is generated from.
    private sealed class Drawing(Loum.Core.SystemSetup setup) : Loum.Core.ISystem
    {
        public Loum.Core.SimRandom Random { get; } = setup.Random;

        public void Run(in Loum.Core.Tick tick) { }
    }

    private static Loum.Core.SimRandom Stream(Loum.Core.Sim sim)
    {
        Drawing? drawing = null;
        sim.Add(setup => drawing = new Drawing(setup));
        return drawing!.Random; // !: Add ran the factory
    }

    [Fact]
    public void A_map_from_terrains_lacking_one_its_generator_draws_or_holding_too_many_is_refused()
    {
        // Data a build made from literals goes through no `check`: the generator says it itself.
        using var sim = new Loum.Core.Sim(1, Data, Loum.Core.SimStart.Empty, 1);
        var random = Stream(sim);
        var lacking = new MessyTerrains([("grass", [("walk", 1L)]), ("dirt", [("walk", 2L)]), ("rock", [])], ["walk"]);
        var many = new MessyTerrains(
            [.. ValueEnumerable.Range(0, 257).Select(static i => ($"t{i}", (((string, long)[])[("walk", 1L)])))],
            ["walk"]
        );

        Assert.Equal(
            "The map's generator gives tiles `water` (decision 412), which the data's `terrains:` doesn't have.",
            Assert
                .Throws<InvalidOperationException>(() => MessyMap.Generate(lacking, MessyObjects.None, 8, random))
                .Message
        );
        Assert.Equal(
            "The data has 257 terrains: a map tells at most 256 apart.",
            Assert
                .Throws<InvalidOperationException>(() => MessyMap.Generate(many, MessyObjects.None, 8, random))
                .Message
        );
        Assert.Throws<ArgumentOutOfRangeException>(() => MessyMap.Generate(lacking, MessyObjects.None, 0, random));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MessyMap.Generate(lacking, MessyObjects.None, MessyMap.MaxSize + 1, random)
        );
    }

    // `data` with a `buildings:` section of `names`, each constructible with a footprint of one tile (decision 503) and
    // placed (decision 508).
    private static string WithBuildings(string data, params string[] names) =>
        data
        + "\nbuildings:\n  types:\n"
        + names
            .AsValueEnumerable()
            .Select(static name =>
                $"    {name}: {{ traits: {{ constructible: {{ points: 10 }}, footprint: {{ tiles: [ \"#\" ] }}, placed: {{}} }} }}\n"
            )
            .JoinToString("");

    [Fact]
    public void The_real_datas_grass_and_dirt_are_buildable_and_water_and_rock_are_not()
    {
        bool? Buildable(EntryKey<TerrainEntry> terrain) => Data.Entry(Data.Id(terrain)).Buildable;

        Assert.Equal(
            (true, true, null, null),
            (Buildable(Terrains.Grass), Buildable(Terrains.Dirt), Buildable(Terrains.Water), Buildable(Terrains.Rock))
        );
    }

    // What the sim's placement check reads (decision 497): a terrain is buildable by its place in the map's table.
    [Fact]
    public void The_sims_terrains_say_which_are_buildable_by_their_place()
    {
        var terrains = MessyTerrains.Of(Data);
        bool Buildable(EntryKey<TerrainEntry> terrain) => terrains.Buildable(terrains.Place(terrain));

        Assert.Equal(
            (true, true, false, false),
            (Buildable(Terrains.Grass), Buildable(Terrains.Dirt), Buildable(Terrains.Water), Buildable(Terrains.Rock))
        );
    }

    // A test's own table names no terrain of the data: none is buildable, nor a place that's no terrain's.
    [Fact]
    public void A_table_not_from_the_data_has_no_buildable_terrain()
    {
        var terrains = new MessyTerrains([("grass", [("walk", 1)]), ("water", [])], ["walk"]);

        Assert.Equal((false, false, false), (terrains.Buildable(0), terrains.Buildable(1), terrains.Buildable(-1)));
    }

    // Decision 497: with no buildable terrain, no constructible building is ever placed; said once, at the first
    // terrain by key, with how many buildings it leaves out; the building named is the first by key, `hut`, though
    // `keep` is written first.
    [Theory]
    [InlineData(new[] { "hut" }, "`hut`, a constructible building,")]
    [InlineData(new[] { "hut", "inn" }, "`hut` and 1 other constructible building")]
    [InlineData(new[] { "keep", "hut", "inn" }, "`hut` and 2 other constructible buildings")]
    public void No_buildable_terrain_while_a_building_is_constructible_is_a_warning_at_the_first_terrain(
        string[] buildings,
        string which
    )
    {
        var load = MovementTests.LoadText(WithBuildings(Small, buildings));

        Assert.NotNull(load.Data); // usable: a Release build's to refuse (decision 307)
        Assert.Empty(Of(load, Severity.Error));
        Assert.Equal(
            [
                (
                    7,
                    $"No terrain is `buildable: true`, so {which} can't be placed anywhere (decision 497): write `buildable: true` on the terrains a building may stand on."
                ),
            ],
            Of(load, Severity.Warning).AsValueEnumerable().Select(static w => (w.Range.Line, w.Message)).ToArray()
        );
    }

    [Fact]
    public void A_buildable_terrain_leaves_constructible_buildings_unwarned()
    {
        Assert.Contains("grass: { cost: { walk: 1 } }", Small, StringComparison.Ordinal);
        var load = MovementTests.LoadText(
            WithBuildings(
                Small.Replace(
                    "grass: { cost: { walk: 1 } }",
                    "grass: { cost: { walk: 1 }, buildable: true }",
                    StringComparison.Ordinal
                ),
                "hut"
            )
        );

        Assert.NotNull(load.Data);
        Assert.Empty(Of(load, Severity.Warning));
    }

    [Fact]
    public void No_buildable_terrain_is_no_warning_while_no_building_is_constructible()
    {
        var load = MovementTests.LoadText(
            Small + "\nbuildings:\n  types:\n    shed: { traits: { footprint: { tiles: [ \"#\" ] } } }\n"
        );

        Assert.NotNull(load.Data);
        Assert.Empty(Of(load, Severity.Warning));
    }
}
