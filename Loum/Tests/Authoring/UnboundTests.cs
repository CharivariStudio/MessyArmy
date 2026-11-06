using Loum.Authoring;

namespace Loum.Tests.Authoring;

/// <summary>
/// What doesn't bind (decisions 281, 306 and 307): a name the data doesn't declare, where it can
/// be dropped, and what no unit a block reaches can ever hold, are each a warning at their line,
/// the item left out; the data still loads. <c>is</c> and a required field naming nothing stay errors.
/// </summary>
public sealed class UnboundTests
{
    // Skeletons hold no hunger; the brute family's units are a grunt (hunger) and a skeleton.
    // GRUNT, SKELETON, BRUTE, ORC and TRAITS are where each test writes its case.
    private const string Text = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: { BRUTE } }
        factions:
          types:
            orc: { is: brute, traits: {} ORC }
        units:
          types:
            grunt: { is: orc, traits: { include: [ hunger ] GRUNT } }
            skeleton: { is: orc, traits: { SKELETON } }
        traits:
          types:
            hunger: { stats: { value: { start: 100, max: 100 } } }
            fury: { modifiers: [ { stat: hunger.value, flat: 1 } ] }
            TRAITS
        """;

    private static DataLoad Load(
        string grunt = "",
        string skeleton = "",
        string brute = "",
        string orc = "",
        string traits = ""
    ) =>
        GameData.Load(
            [
                (
                    "data.yaml",
                    Text.Replace("GRUNT", grunt, StringComparison.Ordinal)
                        .Replace("SKELETON", skeleton, StringComparison.Ordinal)
                        .Replace("BRUTE", brute, StringComparison.Ordinal)
                        .Replace("ORC", orc, StringComparison.Ordinal)
                        .Replace("TRAITS", traits, StringComparison.Ordinal)
                ),
            ],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

    private static string[] Messages(DataLoad load, Severity severity) =>
        [.. load.Diagnostics.AsValueEnumerable().Where(d => d.Severity == severity).Select(static d => d.Message)];

    // The data a load with warnings only still makes.
    private static GameData Loaded(DataLoad load)
    {
        Assert.Empty(Messages(load, Severity.Error));
        Assert.NotNull(load.Data);
        return load.Data;
    }

    private static TraitsData Own(GameData data, Type section, int index) =>
        data.OwnTraitsOf(section, index) ?? throw new InvalidOperationException("The entry writes `traits`.");

    [Fact]
    public void Data_whose_names_all_bind_loads_with_no_warning() => Assert.Empty(Messages(Load(), Severity.Warning));

    [Fact]
    public void An_id_maps_key_naming_no_entry_is_left_out_alone()
    {
        var load = Load(orc: ", recruits: { gruntt: 3, grunt: 1 }");

        Assert.Equal(
            ["`gruntt` isn't in `units`: did you mean `grunt`? This key is left out (decision 281)."],
            Messages(load, Severity.Warning)
        );
        var data = Loaded(load);
        var recruits = data.Entry(data.Find<FactionEntry>("orc")).Recruits;
        Assert.Equal(
            [(data.Find<UnitEntry>("grunt"), 1L)],
            (recruits ?? throw new InvalidOperationException("orc recruits")).Items.ToArray()
        );
    }

    // The text with every case empty, then `old` replaced in the grunt's line: an entry's own field.
    private static DataLoad Grunt(string old, string with) =>
        GameData.Load(
            [
                (
                    "data.yaml",
                    Text.Replace("GRUNT", "", StringComparison.Ordinal)
                        .Replace("SKELETON", "", StringComparison.Ordinal)
                        .Replace("BRUTE", "", StringComparison.Ordinal)
                        .Replace("ORC", "", StringComparison.Ordinal)
                        .Replace("TRAITS", "", StringComparison.Ordinal)
                        .Replace(old, with, StringComparison.Ordinal)
                ),
            ],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

    [Fact]
    public void An_optional_field_naming_no_entry_is_left_unset()
    {
        var load = Grunt("grunt: { is: orc,", "grunt: { is: orc, rival: orx,");

        Assert.Equal(
            ["`orx` isn't in `factions`: did you mean `orc`? This field is left out (decision 281)."],
            Messages(load, Severity.Warning)
        );
        var data = Loaded(load);
        Assert.Null(data.Entry(data.Find<UnitEntry>("grunt")).Rival);
    }

    [Fact]
    public void An_is_naming_no_entry_stays_an_error()
    {
        var load = Grunt("grunt: { is: orc,", "grunt: { is: orx,");

        Assert.Equal(["`orx` isn't in `factions`: did you mean `orc`?"], Messages(load, Severity.Error));
        Assert.Empty(Messages(load, Severity.Warning));
    }

    [Fact]
    public void A_modifier_on_a_stat_its_units_never_hold_is_left_out()
    {
        // Decision 307: a skeleton holds no hunger, and nothing can give it.
        var load = Load(
            skeleton: "modifiers: [ { stat: hunger.value, flat: 5 }, { stat: hunger.value.max, flat: 1 } ]"
        );

        Assert.Equal(
            [
                "`modifiers: { stat: hunger.value, flat: 5 }`: `hunger.value` is on no unit below `skeleton (units)`: it can never apply (decision 307). This modifier is left out (decision 281).",
                "`modifiers: { stat: hunger.value.max, flat: 1 }`: `hunger.value` is on no unit below `skeleton (units)`: it can never apply (decision 307). This modifier is left out (decision 281).",
            ],
            Messages(load, Severity.Warning)
        );
        var data = Loaded(load);
        Assert.Empty(ModifierLines.Of(Own(data, typeof(UnitEntry), data.Find<UnitEntry>("skeleton").Index)));
    }

    [Fact]
    public void A_modifier_on_a_stat_some_unit_below_holds_binds() =>
        Assert.Empty(Messages(Load(brute: "modifiers: [ { stat: hunger.value, flat: 5 } ]"), Severity.Warning)); // the grunt does

    [Fact]
    public void A_named_traits_modifier_none_of_its_holders_can_use_is_left_out()
    {
        var load = Load(skeleton: "include: [ fury ]");

        Assert.Equal(
            [
                "`modifiers: { stat: hunger.value, flat: 1 }`: `hunger.value` is on no unit with `fury`: it can never apply (decision 307). This modifier is left out (decision 281).",
            ],
            Messages(load, Severity.Warning)
        );
        var data = Loaded(load);
        Assert.Empty(ModifierLines.Of(Own(data, typeof(TraitEntry), data.Find<TraitEntry>("fury").Index)));
    }

    [Fact]
    public void A_block_no_unit_holds_isnt_judged()
    {
        // ghost.value is on no unit, and nothing includes lonely: nothing to judge it over, until
        // a skeleton does.
        const string Traits =
            "lonely: { modifiers: [ { stat: ghost.value, flat: 1 } ] }\n    ghost: { stats: { value: { start: 1 } } }";

        Assert.Empty(Messages(Load(traits: Traits), Severity.Warning));
        Assert.Single(Messages(Load(traits: Traits, skeleton: "include: [ lonely ]"), Severity.Warning));
    }

    [Fact]
    public void A_while_left_out_takes_with_it_what_only_its_grant_could_give()
    {
        // The only `while` granting rager reads a stat no brute holds: left out, rager can no
        // longer be gained, so the modifier on its stat goes too, at load as the bake would find it.
        var load = Load(
            brute: "while: [ { when: { stat: ghost.value, below: 5 }, grants: { include: [ rager ] } } ], modifiers: [ { stat: rager.rage.decay, percent: 50 } ]",
            traits: "ghost: { stats: { value: { start: 1 } } }\n    rager: { stats: { rage: { start: 100, max: 100 } } }"
        );

        Assert.Equal(
            [
                "`when { stat: ghost.value, below: 5 }`: `ghost.value` is on no unit below `brute (families)`: this threshold can never be true (decision 220). This `while` is left out (decision 281).",
                "`modifiers: { stat: rager.rage.decay, percent: 50 }`: `rager.rage` is on no unit below `brute (families)`: it can never apply (decision 307). This modifier is left out (decision 281).",
            ],
            Messages(load, Severity.Warning)
        );
        var data = Loaded(load);
        var brute = Own(data, typeof(FamilyEntry), data.Find<FamilyEntry>("brute").Index);
        Assert.Equal((0, 0), (brute.Whiles.Count, ModifierLines.Of(brute).Length));
    }

    [Fact]
    public void A_grant_naming_what_has_no_code_yet_leaves_its_while_out_whole()
    {
        // Decision 306, never a partial grant: `buildr` is new (decision 308), its `while` with it.
        var load = Load(
            brute: "while: [ { when: { has: fury }, grants: { modifiers: [ { stat: buildr.rate, flat: 1 }, { stat: hunger.value, flat: 1 } ] } } ]"
        );

        Assert.Empty(Messages(load, Severity.Warning));
        Assert.Contains(load.Diagnostics, static d => d.Severity == Severity.New);
        var data = Loaded(load);
        Assert.Empty(Own(data, typeof(FamilyEntry), data.Find<FamilyEntry>("brute").Index).Whiles);
    }

    [Fact]
    public void A_traits_field_naming_what_has_no_code_yet_takes_its_chains_value()
    {
        // Decision 308: `ghosty` is new, the field unset as it's read and not written, so the brute's applies.
        var load = Load(
            brute: "stocks: { size: 2, watched: hunger.value }",
            grunt: ", stocks: { watched: ghosty.value }"
        );

        Assert.Empty(Messages(load, Severity.Warning));
        var data = Loaded(load);
        Assert.True(data.Entry(data.Find<UnitEntry>("grunt")).Traits.TryGet<StockData>(out var stocks));
        Assert.Equal("hunger.value", stocks.Watched?.ToString());
    }

    [Fact]
    public void A_traits_field_left_unset_takes_its_chains_value()
    {
        // Decision 306: what's left out isn't written, so the brute's watched stat reaches the grunt.
        var load = Load(
            brute: "stocks: { size: 2, watched: hunger.value }",
            grunt: ", stocks: { watched: hunger.vlaue }"
        );

        Assert.Single(Messages(load, Severity.Warning));
        var data = Loaded(load);
        Assert.True(data.Entry(data.Find<UnitEntry>("grunt")).Traits.TryGet<StockData>(out var stocks));
        Assert.Equal((2L, "hunger.value"), (stocks.Size, stocks.Watched?.ToString()));
    }

    [Fact]
    public void A_grants_modifier_on_a_stat_no_holder_holds_leaves_the_while_out()
    {
        var load = Load(
            skeleton: "while: [ { when: { has: fury }, grants: { modifiers: [ { stat: hunger.value, flat: 1 } ] } } ]"
        );

        Assert.Equal(
            [
                "`when { has: fury }`: its grant's `modifiers: { stat: hunger.value, flat: 1 }` is on a stat no unit below `skeleton (units)` holds, `hunger.value`: it can never apply (decision 307). This `while` is left out (decision 281).",
            ],
            Messages(load, Severity.Warning)
        );
        var data = Loaded(load);
        Assert.Empty(Own(data, typeof(UnitEntry), data.Find<UnitEntry>("skeleton").Index).Whiles);
    }

    [Fact]
    public void A_stat_a_while_can_give_binds_where_it_can_be_gained()
    {
        // Decision 305: the brutes can gain rage, so a modifier on it there binds; a skeleton of
        // another family couldn't.
        var load = Load(
            brute: "while: [ { when: { has: fury }, grants: { include: [ rager ] } } ], modifiers: [ { stat: rager.rage.decay, percent: 50 } ]",
            traits: "rager: { stats: { rage: { start: 100, max: 100 } } }"
        );

        Assert.Empty(Messages(load, Severity.Warning));
        var data = Loaded(load);
        Assert.Single(ModifierLines.Of(Own(data, typeof(FamilyEntry), data.Find<FamilyEntry>("brute").Index)));
    }

    [Fact]
    public void A_builder_throws_on_what_the_load_would_leave_out()
    {
        // Decision 307: data built by hand meets the load's check, as an error.
        var builder = new GameDataBuilder(LoumGame.Definition);
        builder.Settings(new SimSettings { TicksPerSecond = 20 });
        var families = builder.Section<FamilyEntry>(["brute"]);
        var factions = builder.Section<FactionEntry>(["orc"]);
        var units = builder.Section<UnitEntry>(["skeleton"]);
        var traits = builder.Section<TraitEntry>(["hunger"]);
        var stats = builder.Keys<StatData>(["hunger.value"]);
        builder.Entry(families[0], new FamilyEntry { Traits = builder.Traits([]) });
        builder.Entry(factions[0], new FactionEntry { Is = families[0], Traits = builder.Traits([]) });
        builder.Entry(
            traits[0],
            new TraitEntry
            {
                Traits = builder.Traits([
                    builder.Keyed([(stats[0], new StatData { Start = 1 }, StatData.Bit(nameof(StatData.Start)))]),
                ]),
            }
        );
        builder.Entry(
            units[0],
            new UnitEntry
            {
                Is = factions[0],
                Traits = builder.Traits([
                    builder.Modifiers((builder.Stat(stats[0]), StatPart.Value, AmountKind.Flat, 100)),
                ]),
            }
        );

        Assert.StartsWith(
            "`modifiers: { stat: hunger.value, flat: 1 }`: `hunger.value` is on no unit below `skeleton (units)`",
            Assert.Throws<InvalidOperationException>(builder.Build).Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_traits_stat_field_naming_no_stat_is_left_unset()
    {
        var load = Load(grunt: ", stocks: { size: 1, watched: hunger.vlaue }");

        Assert.Equal(
            ["`hunger.vlaue` isn't a stat: did you mean `hunger.value`? This field is left out (decision 281)."],
            Messages(load, Severity.Warning)
        );
        var data = Loaded(load);
        Assert.True(data.Entry(data.Find<UnitEntry>("grunt")).Traits.TryGet<StockData>(out var stocks));
        Assert.Equal((1L, null), (stocks.Size, stocks.Watched));
    }

    [Fact]
    public void A_stat_only_a_left_out_tune_wrote_is_no_stat_to_name()
    {
        // Decision 306: the tune names nothing, so `hunger.valeu` isn't a stat, though its key was written.
        var load = Load(
            grunt: ", hunger: { stats: { valeu: { start: 50 } } }, modifiers: [ { stat: hunger.valeu, flat: 5 } ]"
        );

        Assert.Equal(
            [
                "`hunger.valeu` has no stat to tune: `traits.hunger` declares `hunger.value`, under `stats:` (decision 304). This tune is left out (decision 281).",
                "`hunger.valeu` isn't a stat: did you mean `hunger.value`? This modifier is left out (decision 281).",
            ],
            Messages(load, Severity.Warning)
        );
        var data = Loaded(load);
        Assert.Empty(ModifierLines.Of(Own(data, typeof(UnitEntry), data.Find<UnitEntry>("grunt").Index)));
        var stats = data.Entry(data.Find<UnitEntry>("grunt")).Traits.Keyed<StatData>().ToArray();
        Assert.Equal(["hunger.value"], stats.AsValueEnumerable().Select(s => data.Key(s.Key)).ToArray()); // the tune's key left with it
    }

    [Fact]
    public void An_optional_is_naming_no_entry_stays_an_error()
    {
        // A template's `is` is optional, and still its chain: dropping it would change what it is.
        var load = Grunt("traits:\n  types:", "templates:\n  types:\n    a: { is: bb }\n    b: {}\ntraits:\n  types:");

        Assert.Equal(["`bb` isn't in `templates`: did you mean `b`?"], Messages(load, Severity.Error));
    }

    [Fact]
    public void A_sections_blocks_modifier_is_judged_over_its_entries_not_only_units()
    {
        // Decision 307: templates aren't units, but anything spawned from one can hold the block.
        var load = Grunt(
            "traits:\n  types:",
            "templates:\n  traits: { modifiers: [ { stat: hunger.value, flat: 1 } ] }\n  types:\n    a: {}\ntraits:\n  types:"
        );

        Assert.Equal(
            [
                "`modifiers: { stat: hunger.value, flat: 1 }`: `hunger.value` is on no unit below `all templates`: it can never apply (decision 307). This modifier is left out (decision 281).",
            ],
            Messages(load, Severity.Warning)
        );
    }
}
