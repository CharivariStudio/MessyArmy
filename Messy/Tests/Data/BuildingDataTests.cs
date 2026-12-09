using Loum.Authoring;
using Loum.Values;
using Messy.Game;
using Messy.Game.Traits;
using Messy.Tests.Game;

namespace Messy.Tests.Data;

/// <summary>
/// Buildings in the data (decision 503): a <c>constructible</c> building needs a <c>footprint</c> trait, the tiles it
/// covers, and <c>check</c> refuses one without at its <c>traits:</c>.
/// </summary>
public sealed class BuildingDataTests
{
    private static GameData Data => GameDataFileTests.Data;

    // The smallest data with buildings: a map's terrains, grass buildable so no warning is said of them (decision 497),
    // and a unit. `Load`'s `buildings` is the `buildings:` section's lines, from line 15.
    private const string Small = """
        sim: { ticks_per_second: 20 }
        start: { factions: 1 }
        map: { size: 8, sub_tiles: 5 }
        terrains:
          types:
            grass: { cost: { walk: 1 }, buildable: true }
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

    private const string Footprint = "footprint: { tiles: [ \"#\" ] }";

    // A building to construct: `constructible`, and `placed`, which it needs to stand where it's built (decision 508).
    private const string Site = "constructible: { points: 10 }, placed: {}";

    private static DataLoad Load(string buildings) => MovementTests.LoadText(Small + buildings);

    private static Diagnostic[] Of(DataLoad load, Severity severity) =>
        load.Diagnostics.AsValueEnumerable().Where(d => d.Severity == severity).ToArray();

    private static string Refusal(string building) =>
        $"`{building}` is constructible but holds no `footprint`: write the tiles it covers under its `traits:`, `footprint: {{ tiles: [ \"##\", \"#.\" ] }}`, each `#` a tile it covers and `.` one it leaves free (decision 503).";

    [Fact]
    public void The_real_datas_constructible_buildings_each_have_a_footprint()
    {
        var constructible = 0;
        foreach (var building in Data.Ids<BuildingEntry>())
        {
            var traits = Data.Entry(building).Traits;
            if (!traits.Has<ConstructibleData>())
                continue;
            constructible++;
            Assert.True(traits.Has<FootprintData>(), $"`{Data.Key(building)}` has no footprint.");
        }

        Assert.NotEqual(0, constructible); // the data has buildings to build: this test reads some
    }

    [Fact]
    public void A_constructible_building_without_a_footprint_is_an_error_at_its_traits()
    {
        var load = Load($"buildings:\n  types:\n    hut:\n      traits: {{ {Site} }}\n");

        Assert.Null(load.Data);
        Assert.Equal(
            [(19, Refusal("hut"))],
            Of(load, Severity.Error).AsValueEnumerable().Select(static e => (e.Range.Line, e.Message)).ToArray()
        );
    }

    // Decision 508: a building placed in play is spawned at its point, its `Position`, which `placed` alone gives.
    [Fact]
    public void A_constructible_building_that_isnt_placed_is_an_error_at_its_traits()
    {
        var load = Load(
            $"buildings:\n  types:\n    hut:\n      traits: {{ constructible: {{ points: 10 }}, {Footprint} }}\n"
        );

        Assert.Null(load.Data);
        var error = Assert.Single(Of(load, Severity.Error));
        Assert.StartsWith("`hut` is constructible but not `placed`", error.Message, StringComparison.Ordinal);
        Assert.Equal(19, error.Range.Line);
    }

    [Fact]
    public void A_constructible_building_with_a_footprint_loads_with_its_tiles()
    {
        var load = Load(
            $"buildings:\n  types:\n    hut: {{ traits: {{ {Site}, footprint: {{ tiles: [ \"##\", \"#.\" ] }} }} }}\n"
        );

        var data = Assert.IsType<GameData>(load.Data);
        Assert.Empty(Of(load, Severity.Error));
        Assert.Empty(Of(load, Severity.Warning));
        Assert.True(data.Entry(data.Find<BuildingEntry>("hut")).Traits.TryGet<FootprintData>(out var footprint));
        Assert.Equal(TileGrid.Of("##", "#."), footprint.Tiles);
    }

    // A building placed already built, by the level, covers tiles without being built (decision 503).
    [Fact]
    public void A_footprint_without_constructible_loads()
    {
        var load = Load($"buildings:\n  types:\n    ruin: {{ traits: {{ {Footprint} }} }}\n");

        Assert.NotNull(load.Data);
        Assert.Empty(Of(load, Severity.Error));
        Assert.Empty(Of(load, Severity.Warning));
    }

    [Fact]
    public void A_building_with_neither_loads()
    {
        var load = Load("buildings:\n  types:\n    marker: { traits: {} }\n");

        Assert.NotNull(load.Data);
        Assert.Empty(Of(load, Severity.Error));
        Assert.Empty(Of(load, Severity.Warning));
    }

    // The section's own `traits:` block gives every building its traits (decision 285): `constructible` from there
    // without a footprint is refused at each building, each at its own `traits:`.
    [Fact]
    public void Constructible_from_the_sections_block_without_a_footprint_is_an_error_at_each_building()
    {
        var load = Load(
            $"buildings:\n  traits: {{ {Site} }}\n  types:\n    hut: {{ traits: {{}} }}\n    inn: {{ traits: {{}} }}\n"
        );

        Assert.Null(load.Data);
        Assert.Equal(
            [(19, Refusal("hut")), (20, Refusal("inn"))],
            Of(load, Severity.Error).AsValueEnumerable().Select(static e => (e.Range.Line, e.Message)).ToArray()
        );
    }

    [Fact]
    public void A_footprint_from_the_sections_block_counts_for_each_constructible_building()
    {
        var load = Load(
            $"buildings:\n  traits: {{ {Footprint} }}\n  types:\n    hut: {{ traits: {{ {Site} }} }}\n    inn: {{ traits: {{ {Site} }} }}\n"
        );

        Assert.NotNull(load.Data);
        Assert.Empty(Of(load, Severity.Error));
        Assert.Empty(Of(load, Severity.Warning));
    }

    // Decision 94: a game's checks run on data with no error, so a footprint whose grid is refused gives the grid's
    // error alone, never this check's as well.
    [Fact]
    public void A_footprint_whose_grid_is_refused_gives_the_grids_error_alone()
    {
        var load = Load(
            $"buildings:\n  types:\n    hut: {{ traits: {{ {Site}, footprint: {{ tiles: [ \"..\" ] }} }} }}\n"
        );

        Assert.Null(load.Data);
        var error = Assert.Single(Of(load, Severity.Error));
        Assert.Equal(
            (18, "`tiles` covers no tile: write `#` on the tiles it covers."),
            (error.Range.Line, error.Message)
        );
    }
}
