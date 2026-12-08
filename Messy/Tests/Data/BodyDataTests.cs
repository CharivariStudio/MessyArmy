using Loum.Authoring;
using Loum.Core;
using Messy.Game;
using Messy.Game.Traits;
using Messy.Tests.Game;

namespace Messy.Tests.Data;

/// <summary>
/// Bodies in the data (decision 474): the <c>bodies:</c> section, a unit's <c>mobile: { body }</c>, the route kinds the
/// pairs of a kind of movement and a body make, and what <c>check</c> says of them.
/// </summary>
public sealed class BodyDataTests
{
    // The smallest data with bodies: a small and a large walker, and a rat with none; the lines a test changes each on
    // its own.
    internal const string Small = """
        sim: { ticks_per_second: 20 }
        start: { factions: 1 }
        map: { size: 16, sub_tiles: 5 }
        terrains:
          types:
            grass: { cost: { walk: 1 } }
            dirt: { cost: { walk: 2 } }
            water: { cost: { swim: 1 } }
            rock: { cost: {} }
        bodies:
          types:
            small: { radius: 0.2 }
            large: { radius: 0.4 }
        families: { types: { folk: { traits: {} } } }
        factions: { types: { band: { is: folk, recruits: { goblin: 1, ogre: 1, rat: 1 }, traits: {} } } }
        units:
          traits: { placed: {} }   # it stands on the map (decision 508), as the data's units do
          types:
            goblin: { is: band, traits: { mobile: { speed: 2.5, body: small } } }
            ogre: { is: band, traits: { mobile: { speed: 1.5, body: large } } }
            rat: { is: band, traits: { mobile: { speed: 3 } } }
        """;

    private static DataLoad Load(string old, string written)
    {
        Assert.Contains(old, Small, StringComparison.Ordinal);
        return MovementTests.LoadText(Small.Replace(old, written, StringComparison.Ordinal));
    }

    private static Diagnostic[] Of(DataLoad load, Severity severity) =>
        load.Diagnostics.AsValueEnumerable().Where(d => d.Severity == severity).ToArray();

    [Fact]
    public void Each_pair_of_a_kind_of_movement_and_a_body_units_use_is_a_route_kind_check_reports()
    {
        var load = MovementTests.LoadText(Small);

        Assert.True(load.Data is not null, string.Join("\n", load.Diagnostics));
        // `swim` no unit moves by: its cost a warning, and no route kind.
        Assert.Single(Of(load, Severity.Warning));
        Assert.Equal(["3 kinds of movement for routes: walk (point), walk with large, walk with small."], load.Notes);
        var terrains = MessyTerrains.Of(load.Data);
        Assert.Equal(3, terrains.Kinds);
        Assert.Equal(
            [("walk", 0, null), ("walk with large", 400, "large"), ("walk with small", 200, "small")],
            ValueEnumerable
                .Range(0, terrains.Kinds)
                .Select(kind => (terrains.Name(kind), terrains.Radius(kind), terrains.Body(kind)))
                .ToArray()
        );
        Assert.Equal(
            (0, 1, 2),
            (terrains.Kind("walk"), terrains.Kind("walk", "large"), terrains.Kind("walk", "small"))
        );
        Assert.Equal((-1, -1), (terrains.Kind("swim"), terrains.Kind("walk", "huge")));
        // `check` prints it after the diagnostics, before the counts.
        var folder = Directory.CreateTempSubdirectory("messy-bodies-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "messy.yaml"), Small);
            var (code, output) = Loum.TestSupport.DataKit.Check(folder.FullName, LoumGame.Definition, folder.FullName);
            Assert.Equal(0, code);
            Assert.Contains(
                "\n3 kinds of movement for routes: walk (point), walk with large, walk with small.\n\n0 error(s), 1 warning(s)",
                output.ReplaceLineEndings("\n"),
                StringComparison.Ordinal
            );
        }
        finally
        {
            folder.Delete(recursive: true);
        }
        // A body's routes cost what its kind of movement does: terrains don't change.
        Assert.Equal(
            (1, 2, 0),
            (terrains.Cost(1, terrains.Place("grass")), terrains.Cost(1, terrains.Place("dirt")), terrains.Cost(1, 2))
        );
    }

    [Fact]
    public void A_body_no_section_has_is_a_warning_a_release_build_fails_on_and_a_debug_run_takes_as_none()
    {
        // Decision 306, as every optional name the data doesn't declare: the field is left out, with a warning at it,
        // the plan's refusal of an unknown body. The bake prints it as an MSBuild warning, which a Release build fails
        // on (MSBuildWarningsAsErrors, decision 281); a Debug run loads the ogre as a point.
        var text = Small.Replace(
            "mobile: { speed: 1.5, body: large }",
            "mobile: { speed: 1.5, body: huge }",
            StringComparison.Ordinal
        );
        var load = MovementTests.LoadText(text);

        Assert.Empty(Of(load, Severity.Error));
        var warning = Assert.Single(
            Of(load, Severity.Warning),
            static w => w.Message.Contains("huge", StringComparison.Ordinal)
        );
        Assert.StartsWith("`huge` isn't in `bodies`", warning.Message, StringComparison.Ordinal);
        Assert.EndsWith("This field is left out (decision 281).", warning.Message, StringComparison.Ordinal);
        Assert.Equal(20, warning.Range.Line);
        var data = load.Data!; // !: loaded, a warning no refusal in a Debug run
        var ogre = data.Ids<UnitEntry>().ToArray().AsValueEnumerable().First(id => data.Key(id) == "ogre");
        Assert.True(data.Entry(ogre).Traits.TryGet<MobileData>(out var mobile) && mobile.Body is null);
        Assert.Equal(2, MessyTerrains.Of(data).Kinds); // walk (point), walk with small: the ogre a point
        var folder = Directory.CreateTempSubdirectory("messy-bodies-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "messy.yaml"), text);
            var (code, output) = Loum.TestSupport.DataKit.Bake(
                folder.FullName,
                Path.Combine(folder.FullName, "Baked.cs"),
                "Baked",
                LoumGame.Definition,
                folder.FullName
            );
            Assert.Equal(0, code); // what a Debug build passes; a Release build fails on the warning line
            Assert.Contains("warning LOUMDATA: `huge` isn't in `bodies`", output, StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(
        "0.6",
        "`large`'s radius is 0.6 tiles: a body's is 0 to 0.5 tile, so a unit still fits a corridor one tile wide."
    )]
    [InlineData(
        "1",
        "`large`'s radius is 1 tiles: a body's is 0 to 0.5 tile, so a unit still fits a corridor one tile wide."
    )]
    [InlineData("0.5001", "")]
    [InlineData("-0.1", "")]
    public void A_radius_past_half_a_tile_or_below_0_is_an_error(string radius, string message)
    {
        var load = Load("large: { radius: 0.4 }", $"large: {{ radius: {radius} }}");

        Assert.Null(load.Data);
        var error = Assert.Single(Of(load, Severity.Error));
        if (message.Length > 0)
            Assert.Equal(message, error.Message);
        Assert.Equal(13, error.Range.Line);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("0.5")]
    [InlineData("0.001")]
    public void A_radius_from_0_to_half_a_tile_is_taken(string radius)
    {
        var load = Load("large: { radius: 0.4 }", $"large: {{ radius: {radius} }}");

        Assert.True(load.Data is not null, string.Join("\n", load.Diagnostics));
        var terrains = MessyTerrains.Of(load.Data);
        Assert.Equal(
            (int)(decimal.Parse(radius, System.Globalization.CultureInfo.InvariantCulture) * 1000),
            terrains.Radius(terrains.Kind("walk", "large"))
        );
    }

    [Fact]
    public void More_pairs_of_a_kind_of_movement_and_a_body_than_a_map_holds_routes_for_is_an_error()
    {
        // 16 bodies each a unit's, and the rat a point: 17 route kinds, one more than a map holds (decision 474).
        var bodies = ValueEnumerable.Range(1, Map.MaxKinds).Select(static b => $"b{b:00}: {{ radius: 0.1 }}");
        var units = ValueEnumerable
            .Range(1, Map.MaxKinds)
            .Select(static b => $"u{b:00}: {{ is: band, traits: {{ mobile: {{ speed: 1, body: b{b:00} }} }} }}");
        var text = Small
            .Replace(
                "small: { radius: 0.2 }",
                "small: { radius: 0.2 }\n    " + bodies.JoinToString("\n    "),
                StringComparison.Ordinal
            )
            .Replace(
                "rat: { is: band, traits: { mobile: { speed: 3 } } }",
                "rat: { is: band, traits: { mobile: { speed: 3 } } }\n    " + units.JoinToString("\n    "),
                StringComparison.Ordinal
            )
            .Replace(
                "goblin: { is: band, traits: { mobile: { speed: 2.5, body: small } } }",
                "",
                StringComparison.Ordinal
            )
            .Replace(
                "ogre: { is: band, traits: { mobile: { speed: 1.5, body: large } } }",
                "",
                StringComparison.Ordinal
            )
            .Replace("recruits: { goblin: 1, ogre: 1, rat: 1 }", "recruits: { rat: 1 }", StringComparison.Ordinal);

        var load = MovementTests.LoadText(text);

        Assert.Null(load.Data);
        var error = Assert.Single(Of(load, Severity.Error));
        Assert.StartsWith(
            "The units move by 17 pairs of a kind of movement and a body (walk (point), walk with b01, ",
            error.Message,
            StringComparison.Ordinal
        );
        Assert.EndsWith(
            "walk with b16): a map holds routes for at most 16, each pair a set of them. Give the units of a `moves` fewer bodies.",
            error.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_route_kinds_movement_is_its_kind_of_movements_place_in_the_data()
    {
        // Decision 495: by its place among every kind the terrains list (`swim` before `walk`, ordinal), not among
        // those some route kind moves by, as a map file's movements are read (decision 488).
        var terrains = new MessyTerrains(
            [("grass", [("walk", 1L)]), ("water", [("swim", 1L)])],
            [("walk", null, 0), ("walk", "large", 400)]
        );

        Assert.Equal(1, terrains.Movement(terrains.Kind("walk", null)));
        Assert.Equal(1, terrains.Movement(terrains.Kind("walk", "large")));
        Assert.Equal(-1, terrains.Movement(terrains.Kinds));
        Assert.Equal(-1, terrains.Movement(-1));
    }
}
