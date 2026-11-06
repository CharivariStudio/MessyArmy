using Loum.Authoring;

namespace Loum.Tests.Authoring;

/// <summary>
/// Line traits (decisions 317 and 318): a list whose lines add up where other traits merge field
/// by field, a scalar the short form of the first field; a stat with its part (decision 322) and a
/// choice of keys (decisions 323 and 324). The test game's <c>marks</c> and <c>doses</c>.
/// </summary>
public sealed class LineTraitsTests
{
    // A grunt (orc, brute family) and a sage (orc). FAMILY, ORC, UNITS, GRUNT, SAGE and TRAITS are where each test writes its case.
    private const string Text = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: { FAMILY } }
        factions:
          types:
            orc: { is: brute, traits: { ORC } }
        units:
          traits: { include: [ calm ] UNITS }
          types:
            grunt: { is: orc, traits: { GRUNT } }
            sage: { is: orc, traits: { SAGE } }
        traits:
          types:
            calm: { stats: { value: { start: 50, max: 100 } } }
            TRAITS
        """;

    private static DataLoad Load(
        string grunt = "",
        string sage = "",
        string family = "",
        string units = "",
        string traits = "",
        string orc = ""
    ) =>
        GameData.Load(
            [
                (
                    "data.yaml",
                    Text.Replace("GRUNT", grunt, StringComparison.Ordinal)
                        .Replace("SAGE", sage, StringComparison.Ordinal)
                        .Replace("FAMILY", family, StringComparison.Ordinal)
                        .Replace("ORC", orc, StringComparison.Ordinal)
                        .Replace("UNITS", units, StringComparison.Ordinal)
                        .Replace("TRAITS", traits, StringComparison.Ordinal)
                ),
            ],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

    private static string[] Messages(DataLoad load, Severity severity) =>
        [.. load.Diagnostics.AsValueEnumerable().Where(d => d.Severity == severity).Select(static d => d.Message)];

    private static GameData Loaded(DataLoad load)
    {
        Assert.Empty(Messages(load, Severity.Error));
        Assert.NotNull(load.Data);
        return load.Data;
    }

    private static TraitBlock Unit(GameData data, string unit) => data.Entry(data.Find<UnitEntry>(unit)).Traits;

    // Each mark as (stat path, weight).
    private static (string Stat, long? Weight)[] Marks(TraitBlock traits) =>
        [.. traits.Lines<MarkData>().AsValueEnumerable().Select(static m => (m.Stat.ToString(), m.Weight))];

    [Fact]
    public void A_line_reads_its_fields_or_its_first_field_alone()
    {
        var data = Loaded(Load(grunt: "marks: [ calm.value, { stat: calm.value.decay, weight: 2 } ]"));

        Assert.Equal([("calm.value", null), ("calm.value.decay", 2L)], Marks(Unit(data, "grunt")));
    }

    [Theory]
    [InlineData("marks: { stat: calm.value }", "`marks` is a list, a mark each: `marks: [ { stat: ... } ]`.")]
    [InlineData("marks: [ [ calm.value ] ]", "A mark is a map of its fields, or its `stat` alone: `{ stat: ... }`.")]
    [InlineData("marks: [ { weight: 1 } ]", "A mark needs `stat`.")]
    [InlineData("marks: [ { stat: calm.value, weight: -1 } ]", "`weight` is -1: it's at least 0.")]
    public void A_line_the_data_cant_mean_is_an_error(string grunt, string error) =>
        Assert.Contains(error, Messages(Load(grunt: grunt), Severity.Error));

    [Fact]
    public void A_line_with_an_error_isnt_kept()
    {
        // Nothing reads half a line: the stat refused, its weight goes with it.
        var load = Load(grunt: "marks: [ { stat: calm.value.speed, weight: 1 } ]");

        Assert.Single(Messages(load, Severity.Error));
        Assert.Empty(Messages(load, Severity.Warning));
    }

    [Fact]
    public void A_line_naming_a_stat_no_trait_declares_is_left_out_alone_with_a_warning()
    {
        var load = Load(grunt: "marks: [ calm.vlaue, calm.value ]");

        Assert.Equal(
            ["`calm.vlaue` isn't a stat: did you mean `calm.value`? This mark is left out (decision 281)."],
            Messages(load, Severity.Warning)
        );
        Assert.Equal([("calm.value", null)], Marks(Unit(Loaded(load), "grunt")));
    }

    [Fact]
    public void A_line_naming_what_has_no_code_yet_is_new_and_left_out()
    {
        var load = Load(grunt: "marks: [ awareness.value ]");

        Assert.Contains(
            load.Diagnostics,
            static d =>
                d.Severity == Severity.New
                && d.Message.StartsWith("`awareness.value` isn't implemented yet", StringComparison.Ordinal)
        );
        var data = Loaded(load);
        Assert.Empty(Marks(Unit(data, "grunt")));
        Assert.DoesNotContain("marks", data.Dump(), StringComparison.Ordinal); // a trait whose lines all went holds none
    }

    [Fact]
    public void A_levels_lines_are_its_own_its_includes_then_its_sections_block()
    {
        // b and c both include a: its line comes once (decisions 153 and 318).
        var data = Loaded(
            Load(
                grunt: "include: [ b, c ], marks: [ calm.value.max ]",
                units: ", marks: [ calm.value.min ]",
                traits: "a: { marks: [ calm.value ] }\n    b: { include: [ a ] }\n    c: { include: [ a ], marks: [ calm.value.decay ] }"
            )
        );

        Assert.Equal(
            [("calm.value.max", null), ("calm.value", null), ("calm.value.decay", null), ("calm.value.min", null)],
            Marks(Unit(data, "grunt"))
        );
    }

    [Fact]
    public void Each_level_of_a_chain_keeps_its_own_lines()
    {
        // Lines add up down a chain, each on its own prefab (decision 153): never merged into the unit's.
        var data = Loaded(Load(grunt: "marks: [ calm.value.max ]", family: "marks: [ calm.value ]"));

        Assert.Equal([("calm.value.max", null)], Marks(Unit(data, "grunt")));
        Assert.Equal([("calm.value", null)], Marks(data.Entry(data.Find<FamilyEntry>("brute")).Traits));
        Assert.Null(data.HeldOf(typeof(UnitEntry), data.Find<UnitEntry>("grunt").Index)!.Find<MarkData>()); // !: grunt holds traits
    }

    [Fact]
    public void A_lines_optional_field_naming_no_stat_is_left_unset_the_line_kept()
    {
        var load = Load(grunt: "marks: [ { stat: calm.value, also: calm.vlaue } ]");

        Assert.Equal(
            ["`calm.vlaue` isn't a stat: did you mean `calm.value`? This field is left out (decision 281)."],
            Messages(load, Severity.Warning)
        );
        var mark = Assert.Single(Unit(Loaded(load), "grunt").Lines<MarkData>());
        Assert.Equal(("calm.value", null), (mark.Stat.ToString(), mark.Also));
    }

    [Theory]
    [InlineData("modifiers", "modifier")]
    [InlineData("map_objects", "map_object")]
    [InlineData("abilities", "ability")]
    [InlineData("status", "status")]
    [InlineData("basis", "basis")]
    [InlineData("glass", "glass")]
    [InlineData("average", "average")]
    [InlineData("s", "s")]
    public void A_lines_noun_is_its_key_in_the_singular(string key, string noun) =>
        Assert.Equal(noun, DataKeys.Singular(key));

    [Fact]
    public void A_trait_tree_shows_each_line_as_written()
    {
        var data = Loaded(Load(grunt: "marks: [ calm.value, { stat: calm.value.decay, weight: 2 } ]"));

        var lines = data.TraitTree("units", "grunt")!.AsValueEnumerable().Select(static l => l.Text).ToArray(); // !: grunt is there
        Assert.Contains("marks: calm.value", lines);
        Assert.Contains("marks: { stat: calm.value.decay, weight: 2 }", lines);
    }

    [Fact]
    public void A_grant_holds_a_line_traits_lines()
    {
        var data = Loaded(
            Load(
                family: "while: [ { when: { has: calm }, grants: { marks: [ calm.value ], modifiers: [ { stat: calm.value, flat: 1 } ] } } ]"
            )
        );

        var rule = Assert.Single(data.OwnTraitsOf(typeof(FamilyEntry), data.Find<FamilyEntry>("brute").Index)!.Whiles); // !: written
        var grant = Assert.Single(rule.Grants).Traits;
        Assert.Single(grant.LinesOf<MarkData>());
        Assert.Single(grant.LinesOf<ModifierData>());
    }

    [Fact]
    public void A_grants_line_trait_the_sim_doesnt_apply_is_listed_as_not_in_the_sim()
    {
        // Decision 108: marks has no Bake, and nothing applies a game's lines in play yet; the sim sums modifiers itself.
        var load = Load(
            family: "while: [ { when: { has: calm }, grants: { marks: [ calm.value ], modifiers: [ { stat: calm.value, flat: 1 } ] } } ]"
        );

        var news = load
            .Diagnostics.AsValueEnumerable()
            .Where(static d => d.Severity == Severity.New)
            .Select(static d => d.Message)
            .ToArray();
        Assert.Contains("`marks` has no Bake yet: it's read and checked, and not in the sim", news);
        Assert.DoesNotContain(news, static m => m.StartsWith("`modifiers`", StringComparison.Ordinal));
    }

    [Fact]
    public void A_grants_lines_optional_stat_naming_none_is_left_unset_and_bakes()
    {
        var load = Load(
            family: "while: [ { when: { has: calm }, grants: { marks: [ { stat: calm.value, also: calm.vlaue } ] } } ]"
        );

        Assert.Equal(
            ["`calm.vlaue` isn't a stat: did you mean `calm.value`? This field is left out (decision 281)."],
            Messages(load, Severity.Warning)
        );
        var data = Loaded(load);
        var rule = Assert.Single(data.OwnTraitsOf(typeof(FamilyEntry), data.Find<FamilyEntry>("brute").Index)!.Whiles); // !: written
        Assert.Null(Assert.Single(Assert.Single(rule.Grants).Traits.LinesOf<MarkData>()).Data.Also);
        Assert.Contains("Lines<", ContentCode.Write(data, "Probe", "data"), StringComparison.Ordinal); // the bake names no stat that didn't resolve
    }

    [Fact]
    public void A_named_traits_lines_reach_only_sections_the_trait_is_on()
    {
        // Decision 95 through includes, for a line trait's lines too: marks is on units and families.
        Assert.Contains(
            "`tagged` gives `marks`, which isn't on `factions`.",
            Messages(Load(orc: "include: [ tagged ]", traits: "tagged: { marks: [ calm.value ] }"), Severity.Error)
        );
    }

    [Fact]
    public void A_grants_line_naming_what_has_no_code_yet_leaves_its_while_out()
    {
        var data = Loaded(Load(family: "while: [ { when: { has: calm }, grants: { marks: [ awareness.value ] } } ]"));

        Assert.Empty(data.OwnTraitsOf(typeof(FamilyEntry), data.Find<FamilyEntry>("brute").Index)!.Whiles); // !: written
    }

    [Fact]
    public void A_grants_line_naming_a_stat_no_trait_declares_leaves_its_while_out()
    {
        var load = Load(family: "while: [ { when: { has: calm }, grants: { marks: [ calm.vlaue ] } } ]");

        Assert.Equal(
            ["`calm.vlaue` isn't a stat: did you mean `calm.value`? This `while` is left out (decision 281)."],
            Messages(load, Severity.Warning)
        );
        var data = Loaded(load);
        Assert.Empty(data.OwnTraitsOf(typeof(FamilyEntry), data.Find<FamilyEntry>("brute").Index)!.Whiles); // !: written
    }

    [Fact]
    public void A_modifiers_key_with_no_code_yet_is_new_as_any_traits()
    {
        // Decision 318: a modifier is a trait's line, so a key it doesn't have is the developer's to-do.
        var load = Load(grunt: "modifiers: [ { stat: calm.value, flat: 1, by: 2 } ]");

        Assert.Contains(
            load.Diagnostics,
            static d =>
                d.Severity == Severity.New
                && d.Message.StartsWith("`modifiers.by` isn't implemented yet", StringComparison.Ordinal)
        );
        Assert.Single(Unit(Loaded(load), "grunt").Lines<ModifierData>());
    }

    [Theory]
    [InlineData("flat: 1.5", DoseKind.Flat, 150L)]
    [InlineData("percent: -20", DoseKind.Percent, -20L)]
    public void A_choice_reads_the_key_written(string written, DoseKind kind, long value)
    {
        Assert.True(Unit(Loaded(Load(grunt: $"doses: {{ {written} }}")), "grunt").TryGet<DoseData>(out var dose));
        Assert.Equal(new Choice<DoseKind, long>(kind, value), dose.Amount);
    }

    [Theory]
    [InlineData("doses: { flat: 1, percent: 2 }", "`flat` and `percent` are one choice: write one of them.")]
    [InlineData("doses: { flat: 101 }", "`flat` is 101: it's between -100 and 100.")]
    [InlineData(
        "doses: {}",
        "`units.grunt`'s `doses` needs `flat` or `percent`: no level of its chain writes it (decision 292)."
    )]
    public void A_choice_the_data_cant_mean_is_an_error(string doses, string error) =>
        Assert.Contains(error, Messages(Load(grunt: $"{doses}"), Severity.Error));

    [Fact]
    public void A_choice_written_lower_replaces_the_one_above_whole()
    {
        // One field (decision 324): the unit's percent replaces the family's flat, never both.
        var data = Loaded(Load(grunt: "doses: { percent: 5 }", family: "doses: { flat: 1 }"));

        Assert.True(Unit(data, "grunt").TryGet<DoseData>(out var grunt));
        Assert.Equal(new Choice<DoseKind, long>(DoseKind.Percent, 5), grunt.Amount);
        Assert.True(Unit(data, "sage").TryGet<DoseData>(out var sage));
        Assert.Equal(new Choice<DoseKind, long>(DoseKind.Flat, 100), sage.Amount);
    }

    [Fact]
    public void A_stat_path_and_a_choice_merge_down_a_chain_field_by_field()
    {
        var data = Loaded(
            Load(
                grunt: "doses: { percent: 5 }",
                sage: "doses: { aim: calm.value }",
                family: "doses: { flat: 1, aim: calm.value.max }"
            )
        );

        Assert.True(Unit(data, "grunt").TryGet<DoseData>(out var grunt));
        Assert.Equal((DoseKind.Percent, "calm.value.max"), (grunt.Amount.Kind, grunt.Aim?.ToString()));
        Assert.True(Unit(data, "sage").TryGet<DoseData>(out var sage));
        Assert.Equal(
            (new Choice<DoseKind, long>(DoseKind.Flat, 100), "calm.value"),
            (sage.Amount, sage.Aim?.ToString())
        );
    }

    [Fact]
    public void A_stat_path_is_written_as_a_path() =>
        Assert.Contains(
            "`aim` is a stat, by its trait and its name: `hunger.value`, or `hunger.value.decay` for a part.",
            Messages(Load(grunt: "doses: { flat: 1, aim: [ calm.value ] }"), Severity.Error)
        );

    [Fact]
    public void The_dump_shows_the_key_written()
    {
        var dump = Loaded(Load(grunt: "doses: { percent: 5 }")).Dump();

        Assert.Contains("units.grunt.traits.doses.percent: 5\n", dump, StringComparison.Ordinal);
    }

    [Fact]
    public void A_stat_field_takes_no_part_but_a_stat_path_does()
    {
        // Decision 322: `stocks.watched` names a stat's value; a mark's stat may name a part.
        Assert.Contains(
            "`watched` reads a stat's value: write its trait and its name, as `hunger.value`, with no `.decay`, `.min` or `.max`.",
            Messages(Load(grunt: "stocks: { size: 1, watched: calm.value.decay }"), Severity.Error)
        );
        Assert.Empty(Messages(Load(grunt: "marks: [ calm.value.decay ]"), Severity.Error));
    }

    [Fact]
    public void A_line_trait_is_read_with_Lines_and_Has_and_no_other_with_Lines()
    {
        var data = Loaded(Load(grunt: "modifiers: [ { stat: calm.value, flat: 1 } ]"));
        var grunt = Unit(data, "grunt");

        Assert.True(grunt.Has<ModifierData>());
        Assert.False(Unit(data, "sage").Has<ModifierData>());
        Assert.Throws<InvalidOperationException>(() => grunt.TryGet<ModifierData>(out _));
        Assert.Throws<InvalidOperationException>(() => grunt.Keyed<ModifierData>().Length);
        Assert.Throws<InvalidOperationException>(() => grunt.Lines<DoseData>());
    }

    [Fact]
    public void A_block_whose_lines_all_went_holds_none_of_the_trait()
    {
        // Decision 318: left out as unbound (calm.vlaue), or as on no unit the block reaches (ghost.value, decision 307).
        var data = Loaded(
            Load(
                grunt: "marks: [ calm.vlaue ], modifiers: [ { stat: ghost.value, flat: 1 } ]",
                traits: "ghost: { stats: { value: { start: 1 } } }"
            )
        );

        var own = data.OwnTraitsOf(typeof(UnitEntry), data.Find<UnitEntry>("grunt").Index)!; // !: grunt writes traits
        Assert.Null(own.Find<MarkData>());
        Assert.Null(own.Find<ModifierData>());
        Assert.False(Unit(data, "grunt").Has<MarkData>());
    }

    [Fact]
    public void A_line_trait_written_with_nothing_writes_no_line()
    {
        var load = Load(grunt: "marks: ~");

        Assert.Empty(Messages(load, Severity.Error));
        Assert.False(Unit(Loaded(load), "grunt").Has<MarkData>());
    }

    [Fact]
    public void A_line_trait_isnt_keyed() =>
        Assert.Equal(
            "lines",
            Assert
                .Throws<ArgumentException>(() =>
                    new TraitShape<MarkData>("tags", "tag", [typeof(UnitEntry)], [], lines: true)
                )
                .ParamName
        );

    [Fact]
    public void A_line_trait_never_bakes() =>
        Assert.Equal(
            "bake", // decision 326: its lines reach the sim through trait bits
            Assert
                .Throws<ArgumentException>(() =>
                    new TraitShape<MarkData>(
                        "tags",
                        null,
                        [typeof(UnitEntry)],
                        [],
                        static (in MarkData _, TraitBake _) => { },
                        lines: true
                    )
                )
                .ParamName
        );

    [Fact]
    public void The_builder_gives_lines_only_to_a_line_trait_and_refuses_another_builders_stat()
    {
        var builder = new GameDataBuilder(LoumGame.Definition);
        var calm = builder.Stat(builder.Keys<StatData>(["calm.value"])[0]);
        var foreign = new GameDataBuilder(LoumGame.Definition);
        var theirs = foreign.StatPath(foreign.Stat(foreign.Keys<StatData>(["calm.value"])[0]), StatPart.Value);

        Assert.Throws<InvalidOperationException>(() =>
            builder.Lines([(new DoseData { Amount = new(DoseKind.Flat, 1) }, 0b1UL)])
        );
        Assert.Throws<ArgumentException>(() => builder.Lines([(new MarkData { Stat = theirs }, 0b1UL)]));
        Assert.Throws<ArgumentException>(() =>
            builder.Trait(new DoseData { Amount = new(DoseKind.Flat, 100_01) }) // 100.01 in sim units: past its bound
        );
        Assert.NotNull(builder.Lines([(new MarkData { Stat = builder.StatPath(calm, StatPart.Max) }, 0b1UL)]));
        Assert.Throws<ArgumentException>(() => builder.Lines<MarkData>([])); // a line at least
        Assert.Throws<ArgumentException>(() => builder.Lines([(new MarkData(), 0b1UL)])); // its stat written, and null
        Assert.Contains(
            "isn't one of its keys",
            Assert
                .Throws<ArgumentException>(() => builder.Trait(new DoseData { Amount = new((DoseKind)5, 1) }))
                .Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Loums_own_modifiers_is_declared_once()
    {
        var game = new TraitShape<MarkData>("modifiers", null, [typeof(UnitEntry)], []);
        var shapes = new DataShapes([], [game]);

        Assert.Contains(
            "The trait `modifiers` is declared by both",
            Assert.Throws<ArgumentException>(() => DataShapes.Combine(global::Loum.LoumData.Shapes, shapes)).Message,
            StringComparison.Ordinal
        );
    }
}
