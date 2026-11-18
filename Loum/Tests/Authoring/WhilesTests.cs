using Loum.Authoring;
using Loum.Tests.Core;

namespace Loum.Tests.Authoring;

/// <summary>
/// `while` read by the loader (decisions 196 and 201 to 208): each condition into its postfix
/// operations, printed back as the data writes it; scopes, `is` and thresholds as decided; grants
/// holding only what can be gained in play; every refusal at its line; and the rules carried
/// through includes, the dump, the trait tree, the builder and the bake.
/// </summary>
public sealed class WhilesTests
{
    // Two traits whose stats have zones; berserk and calm_down are named traits a `while` may grant.
    private const string Base = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: {} }
        factions:
          types:
            orc: { is: brute, traits: {} }
        units:
          types:
            grunt: { is: orc, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 70 } } }, grit: { stats: { value: { start: 20 } } } } }
        traits:
          types:
            berserk: { modifiers: [ { stat: grit.value, flat: 10 } ] }
            calm_down: { modifiers: [ { stat: calm.value, percent: 5 } ] }
            fury: { modifiers: [ { stat: grit.value, flat: 1 } ] }
            calm:
              stats:
                value:
                  start: 0
                  max: 100
                  zones:
                    raging: { from: 0 }
                    tense: { from: 40 }
                    serene: { from: 60 }
            grit:
              stats:
                value:
                  start: 0
                  max: 100
                  zones:
                    weak: { from: 0 }
                    strong: { from: 50 }
        """;

    private static DataLoad Load(string text) =>
        GameData.Load([("data.yaml", text)], LoumGame.Definition, Path.Combine(Path.GetTempPath(), "loum-no-assets"));

    private static string[] Errors(string text) =>
        Load(text)
            .Diagnostics.AsValueEnumerable()
            .Where(static d => d.Severity == Severity.Error)
            .Select(static d => d.Message)
            .ToArray();

    private static DataLoad Loaded(string text)
    {
        var load = Load(text);
        Assert.Empty(load.Diagnostics.AsValueEnumerable().Where(static d => d.Severity == Severity.Error).ToArray());
        return load;
    }

    // The grunt's family written with one `while` item.
    private static string Family(string item) =>
        Base.Replace(
            "brute: { traits: {} }",
            $"brute: {{ traits: {{ while: [ {item} ] }} }}",
            StringComparison.Ordinal
        );

    private static WhileRule Rule(GameData data) =>
        Assert.Single(data.TraitsOf(typeof(FamilyEntry), data.Find<FamilyEntry>("brute").Index)!.Whiles); // !: the family writes `traits`

    private static string When(string condition)
    {
        var data = TestSims.Load(Family($"{{ when: {condition}, grants: {{ include: [fury] }} }}"));
        return ConditionOp.Text(Rule(data).When, data, design: false)!; // !: a condition read leaves one truth
    }

    [Theory]
    [InlineData("{ has: berserk }", "{ has: berserk }")]
    [InlineData("{ has: [berserk, calm_down] }", "{ any: [{ has: berserk }, { has: calm_down }] }")]
    [InlineData("{ is: factions.orc }", "{ is: factions.orc }")]
    [InlineData("{ is: [units.grunt, families.brute] }", "{ any: [{ is: units.grunt }, { is: families.brute }] }")]
    [InlineData("{ min: tense }", "{ min: tense }")]
    [InlineData("{ min: tense, max: serene }", "{ min: tense, max: serene }")]
    [InlineData("{ stat: calm.value, below: 20 }", "{ stat: calm.value, below: 2000 }")]
    [InlineData("{ stat: grit.value, at_least: 80, margin: 2 }", "{ stat: grit.value, at_least: 8000, margin: 200 }")]
    [InlineData("{ not: { has: berserk } }", "{ not: { has: berserk } }")]
    [InlineData("{ any: [ { has: berserk }, { min: serene } ] }", "{ any: [{ has: berserk }, { min: serene }] }")]
    [InlineData("[ { is: units.grunt }, { has: berserk } ]", "[{ is: units.grunt }, { has: berserk }]")]
    [InlineData("{ has: berserk, scope: faction }", "{ has: berserk, scope: faction }")]
    [InlineData("{ not: { has: berserk }, scope: family }", "{ not: { has: berserk, scope: family } }")] // a scope reaches every leaf below it
    [InlineData(
        "{ any: [ { has: berserk, scope: type } ], scope: factions.orc }",
        "{ any: [{ has: berserk, scope: type }] }"
    )] // the nearest wins
    [InlineData("{ has: berserk, scope: self }", "{ has: berserk }")]
    public void Each_condition_is_read_into_its_operations_and_prints_back(string condition, string printed) =>
        Assert.Equal(printed, When(condition));

    [Fact]
    public void A_condition_is_its_operations_in_postfix_order()
    {
        var data = TestSims.Load(
            Family(
                "{ when: [ { is: units.grunt }, { any: [ { has: berserk }, { stat: calm.value, below: 20 } ] } ], grants: { include: [fury] } }"
            )
        );

        Assert.Equal(
            [ConditionCode.Is, ConditionCode.Has, ConditionCode.Below, ConditionCode.Any, ConditionCode.All],
            Rule(data).When.AsValueEnumerable().Select(static op => op.Code).ToArray()
        );
        Assert.Equal(
            [2, 2],
            Rule(data).When.AsValueEnumerable().Where(static op => !op.IsLeaf).Select(static op => op.Count).ToArray()
        );
    }

    [Theory]
    [InlineData("", "self")]
    [InlineData("scope: type,", "type")]
    [InlineData("scope: faction,", "faction")]
    [InlineData("scope: family,", "family")]
    [InlineData("scope: factions.orc,", "factions.orc")]
    [InlineData("scope: units.grunt,", "units.grunt")]
    public void A_receiver_is_a_level_of_the_chain_or_a_named_template(string scope, string text)
    {
        var data = TestSims.Load(Family($"{{ when: {{ has: berserk }}, grants: {{ {scope} include: [fury] }} }}"));

        Assert.Equal(text, Assert.Single(Rule(data).Grants).Receiver.Text(data));
    }

    [Theory]
    // The item.
    [InlineData("[ x ]", "A `while` is `{ when, grants }`, each grants block with an optional `scope`.")]
    [InlineData(
        "[ { when: { has: berserk }, grants: { include: [berserk] }, on: 1 } ]",
        "A `while` has `when` and `grants`, not `on`."
    )]
    [InlineData("[ { when: { has: berserk } } ]", "A `while` needs its `when` and its `grants`.")]
    [InlineData("x", "`while` is a list: `while: [ { when: { has: furious }, grants: { include: [berserk] } } ]`.")]
    // Conditions.
    [InlineData("[ { when: [], grants: {} } ]", "An empty list of conditions: write at least one.")]
    [InlineData(
        "[ { when: x, grants: {} } ]",
        "A condition is a map, `{ has: furious }`, or a list of them, all true."
    )]
    [InlineData(
        "[ { when: { has: berserk, is: units.grunt }, grants: {} } ]",
        "One condition a map, as `{ has: furious }`; several, all true, are a list: `[ { has: a }, { is: units.b } ]`."
    )]
    [InlineData(
        "[ { when: { wears: berserk }, grants: {} } ]",
        "`wears` isn't a condition: write `has`, `is`, `min`/`max`, `stat` with `at_least` or `below`, `not` or `any`."
    )]
    [InlineData(
        "[ { when: { any: [] }, grants: {} } ]",
        "`any` is a list of conditions, at least one: `any: [ { has: a }, { has: b } ]`."
    )]
    [InlineData("[ { when: { has: [] }, grants: {} } ]", "An empty list of ids: write at least one.")]
    [InlineData(
        "[ { when: { is: grunt }, grants: {} } ]",
        "`is` names an entry with its section: `factions.goblin` (decision 206)."
    )]
    [InlineData(
        "[ { when: { is: traits.berserk }, grants: {} } ]",
        "`traits` isn't a section of entries a chain holds: write `factions.goblin`, `units.grunt`."
    )]
    // Thresholds (decision 207).
    [InlineData(
        "[ { when: { stat: calm.value }, grants: {} } ]",
        "A threshold has `at_least` or `below`, one of them: `{ stat: hunger.value, below: 20 }`."
    )]
    [InlineData(
        "[ { when: { stat: calm.value, at_least: 1, below: 2 }, grants: {} } ]",
        "A threshold has `at_least` or `below`, one of them: `{ stat: hunger.value, below: 20 }`."
    )]
    [InlineData(
        "[ { when: { stat: calm.value, above: 2 }, grants: {} } ]",
        "A threshold has `stat`, `at_least` or `below`, and `margin`, not `above`."
    )]
    [InlineData(
        "[ { when: { stat: calm.value.decay, below: 2 }, grants: {} } ]",
        "A threshold reads a stat's value: write its name, as `hunger`, with no `.decay`, `.min` or `.max`."
    )]
    [InlineData(
        "[ { when: { stat: \"calm\", below: 2 }, grants: {} } ]",
        "A threshold names its `stat`: `{ stat: hunger.value, below: 20 }`."
    )]
    [InlineData(
        "[ { when: { stat: calm.value, below: 2, margin: -1 }, grants: {} } ]",
        "`margin` is -1: it's between 0 and 10737418."
    )]
    // Zones.
    [InlineData(
        "[ { when: { min: tense, upto: serene }, grants: {} } ]",
        "A range of zones has `min` and `max`, not `upto`."
    )]
    // Scopes (decision 205).
    [InlineData(
        "[ { when: { has: berserk, scope: camp }, grants: {} } ]",
        "There's no camp yet: `scope: camp` comes with it (decision 205)."
    )]
    [InlineData(
        "[ { when: { has: berserk, scope: factoin }, grants: {} } ]",
        "`factoin` isn't a scope: did you mean `faction`?"
    )]
    [InlineData(
        "[ { when: { has: berserk }, grants: { scope: clan } } ]",
        "`clan` isn't a scope: write `self`, `type`, `faction`, `family`, or a template as `factions.goblin` (decision 205)."
    )]
    [InlineData(
        "[ { when: { has: berserk }, grants: { scope: \"self\" } } ]",
        "A scope is a word: `self`, `type`, `faction`, or a template as `factions.goblin`."
    )]
    // Grants (decision 154).
    [InlineData(
        "[ { when: { has: berserk }, grants: x } ]",
        "`grants` is a block, `{ include: [berserk] }`, or a list of them, each with an optional `scope`."
    )]
    [InlineData(
        "[ { when: { has: berserk }, grants: { mobile: { speed: 2 } } } ]",
        "`mobile` can't be gained in play yet (decision 154): `grants` holds line traits (`modifiers`) and named traits (`include`)."
    )]
    [InlineData(
        "[ { when: { has: berserk }, grants: { while: [] } } ]",
        "A `while` in `grants`: write it in a named trait, and include that trait."
    )]
    public void Each_wrong_while_is_an_error_at_its_line(string whiles, string error) =>
        Assert.Contains(
            error,
            Errors(
                Base.Replace(
                    "brute: { traits: {} }",
                    $"brute: {{ traits: {{ while: {whiles} }} }}",
                    StringComparison.Ordinal
                )
            )
        );

    // Decisions 281 and 306: a name the data doesn't declare, in a condition or a grant, leaves the whole `while` out.
    [Theory]
    [InlineData(
        "{ when: { has: berzerk }, grants: { include: [ fury ] } }",
        "`berzerk` isn't in `traits`: did you mean `berserk`?"
    )]
    [InlineData(
        "{ when: { is: units.grumt }, grants: { include: [ fury ] } }",
        "`grumt` isn't in `units`: did you mean `units.grunt`?"
    )]
    [InlineData(
        "{ when: { min: tens }, grants: { include: [ fury ] } }",
        "`tens` isn't in `traits`: did you mean `tense`?"
    )]
    [InlineData(
        "{ when: { has: calm, scope: factions.orx }, grants: { include: [ fury ] } }",
        "`orx` isn't in `factions`: did you mean `factions.orc`?"
    )]
    [InlineData(
        "{ when: { has: calm }, grants: { include: [ fury, furry ] } }",
        "`furry` isn't in `traits`: did you mean `fury`?"
    )] // the whole `while`, not fury alone
    [InlineData(
        "{ when: { has: calm }, grants: { modifiers: [ { stat: grit.vlaue, flat: 1 } ] } }",
        "`grit.vlaue` isn't a stat: did you mean `grit.value`?"
    )]
    [InlineData(
        "{ when: { stat: grit.vlaue, below: 20 }, grants: { include: [ fury ] } }",
        "`grit.vlaue` isn't a stat: did you mean `grit.value`?"
    )]
    public void A_while_naming_nothing_is_left_out_with_a_warning(string item, string why)
    {
        var load = Loaded(Family(item));

        Assert.Equal(
            [why + " This `while` is left out (decision 281)."],
            load.Diagnostics.AsValueEnumerable()
                .Where(static d => d.Severity == Severity.Warning)
                .Select(static d => d.Message)
                .ToArray()
        );
        var data = load.Data!; // !: no error
        Assert.Empty(data.TraitsOf(typeof(FamilyEntry), data.Find<FamilyEntry>("brute").Index)!.Whiles); // !: brute writes `traits`
    }

    [Theory]
    [InlineData("{ min: berserk }", "`berserk` isn't a zone: `min` names a zone of a gauge (decision 176).")]
    [InlineData(
        "{ min: tense, max: strong }",
        "`tense` is a zone of `calm.value` and `strong` of `grit.value`: a range is of one gauge."
    )]
    [InlineData(
        "{ min: weak, max: serene }", // serene, calm's third zone, is past grit's two
        "`weak` is a zone of `grit.value` and `serene` of `calm.value`: a range is of one gauge."
    )]
    [InlineData(
        "{ min: serene, max: tense }",
        "`serene` comes after `tense` in `calm.value`: `min` is the lower zone."
    )]
    public void A_range_of_zones_is_of_one_gauge_lowest_first(string condition, string error) =>
        Assert.Contains(error, Errors(Family($"{{ when: {condition}, grants: {{ include: [berserk] }} }}")));

    [Fact]
    public void The_flicker_check_finds_the_value_trying_each_one_would()
    {
        // Decision 221's check halves its window: on random numbers, the lowest value it finds is
        // the one the first form found trying every value, a few ticks from either state at each.
        var random = new Random(221);
        for (var i = 0; i < 2_000; i++)
        {
            var check = new GameData.FlickerCheck(
                Upward: random.Next(2) == 0,
                Enter: random.Next(-200, 201),
                Stay: random.Next(-200, 201),
                BaseFlat: random.Next(-100, 101),
                BasePercent: random.Next(-99, 301),
                Flat: random.Next(-300, 301),
                Percent: random.Next(-200, 401),
                Negated: random.Next(2) == 0
            );
            long low = random.Next(-2_000, 1),
                high = random.Next(0, 2_001);

            Assert.Equal(TryingEach(check, low, high), check.Lowest(low, high));
        }
    }

    [Fact]
    public void A_grant_of_millions_of_percent_is_checked_at_once()
    {
        // The most the reader takes, granted below 20 % of grit: out of its condition at once. Its
        // window holds about 10⁹ values: trying each one took the loader about a minute.
        var text = Family("{ when: { stat: grit.value, below: 20, margin: 2 }, grants: { include: [fury] } }")
            .Replace(
                "fury: { modifiers: [ { stat: grit.value, flat: 1 } ] }",
                "fury: { modifiers: [ { stat: grit.value, percent: 10000000 } ] }",
                StringComparison.Ordinal
            );
        Assert.NotEqual(
            Family("{ when: { stat: grit.value, below: 20, margin: 2 }, grants: { include: [fury] } }"),
            text
        ); // the grant is the one replaced
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var errors = Errors(text);

        Assert.Contains(errors, e => e.Contains("it would switch every tick (decision 221)", StringComparison.Ordinal));
        // Halving takes a millisecond: ten seconds is far from either form, even on a busy machine.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"The load took {watch.Elapsed}.");
    }

    // The check as first written: every value of the window, a few ticks from either state.
    private static long? TryingEach(GameData.FlickerCheck check, long low, long high)
    {
        for (var raw = low; raw <= high; raw++)
        {
            foreach (var start in new[] { false, true })
            {
                var on = start;
                for (var tick = 0; tick < 4; tick++)
                    on = check.Next(raw, on);
                if (check.Next(raw, on) != on)
                    return raw;
            }
        }
        return null;
    }

    [Fact]
    public void A_while_grants_neither_a_zone_nor_a_trait_holding_a_trait()
    {
        var text = Family("{ when: { has: berserk }, grants: { include: [serene, strider] } }")
            .Replace("  calm_down:", "  strider: { mobile: { speed: 9 } }\n    calm_down:", StringComparison.Ordinal);

        var errors = Errors(text);

        Assert.Contains(
            "`serene` is a zone of `calm.value`: a unit has its trait only while in that zone (decision 180), so a `while` can't grant it.",
            errors
        );
        Assert.Contains(
            "`strider` holds `mobile`, which can't be gained in play yet (decision 154): a `while` grants traits holding line traits (`modifiers`), and stats to its subject (decision 305), for now.",
            errors
        );
    }

    [Fact]
    public void A_trait_granting_itself_back_through_whiles_is_a_cycle()
    {
        var text = Base.Replace(
            "  berserk: { modifiers: [ { stat: grit.value, flat: 10 } ] }",
            "  berserk: { while: [ { when: { has: berserk }, grants: { include: [rage] } } ] }\n    rage: { while: [ { when: { has: rage }, grants: { include: [berserk] } } ] }",
            StringComparison.Ordinal
        );

        Assert.Contains("`berserk` grants itself back through `while`s: berserk → rage → berserk.", Errors(text));
    }

    [Fact]
    public void An_is_cycle_among_things_in_the_world_is_an_error_with_a_while_to_check()
    {
        // The flicker check walks the `is` chain of every entry that can hold the `while`: through
        // a cycle it never ended, and `check`, the bake and the language server hung.
        var errors = Errors(
            Family("{ when: { min: serene }, grants: { include: [calm_down] } }")
                + "\ncritters:\n  types:\n    a: { is: b }\n    b: { is: a }\n"
        );

        Assert.Contains("`a` is in its own `is` chain: a → b → a.", errors);
        Assert.Contains("`b` is in its own `is` chain: b → a → b.", errors);
    }

    [Theory]
    [InlineData("{ held: true }", "held")]
    [InlineData("{ recruited: orc }", "recruited")]
    public void A_condition_planned_in_the_data_is_new_and_leaves_its_while_out(string condition, string key)
    {
        var load = Load(Family($"{{ when: {condition}, grants: {{ include: [berserk] }} }}"));

        Assert.NotNull(load.Data);
        Assert.Contains(
            load.Diagnostics,
            d => d.Severity == Severity.New && d.Message.Contains(key, StringComparison.Ordinal)
        );
        Assert.Empty(load.Data.TraitsOf(typeof(FamilyEntry), 0)!.Whiles); // !: the family writes `traits`
    }

    [Theory]
    [InlineData("{ when: { has: serene }, grants: { include: [fury] } }", false)]
    [InlineData(
        "{ when: [ { is: units.grunt }, { min: tense } ], grants: { modifiers: [ { stat: calm.value, flat: 1 } ] } }",
        false
    )]
    [InlineData("{ when: { has: fury, scope: faction }, grants: { include: [calm_down] } }", false)] // a template's scope (c1d)
    [InlineData("{ when: { stat: calm.value, below: 20, scope: faction }, grants: { include: [fury] } }", false)] // a threshold there: evaluated (decision 336)
    [InlineData("{ when: { stat: calm.value, below: 20 }, grants: { include: [fury] } }", false)] // a threshold (decision 217)
    [InlineData("{ when: { has: serene }, grants: { scope: faction, include: [fury] } }", true)] // another receiver: with buildings (decision 242)
    public void Only_a_while_the_sim_doesnt_evaluate_yet_is_reported_new(string item, bool reported)
    {
        var load = Load(Family(item));

        var news = load
            .Diagnostics.AsValueEnumerable()
            .Count(static d =>
                d.Severity == Severity.New && d.Message.StartsWith("This `while`", StringComparison.Ordinal)
            );
        Assert.Equal(reported ? 1 : 0, news);
    }

    [Fact]
    public void A_named_traits_whiles_come_with_it_through_include()
    {
        var text = Base.Replace(
                "  calm_down: { modifiers: [ { stat: calm.value, percent: 5 } ] }",
                "  calm_down: { while: [ { when: { min: serene }, grants: { include: [berserk] } } ] }",
                StringComparison.Ordinal
            )
            .Replace("include: [ calm, grit ]", "include: [ calm, grit, calm_down ]", StringComparison.Ordinal);
        var data = TestSims.Load(text);

        var rule = Assert.Single(data.TraitsOf(typeof(UnitEntry), 0)!.Whiles); // !: the grunt writes `traits`
        Assert.Equal("when { min: serene }", rule.Text(data, design: false));
    }

    [Fact]
    public void The_dump_and_the_trait_tree_show_each_while_and_its_grants()
    {
        var data = TestSims.Load(
            Family(
                "{ when: { has: fury, scope: faction }, grants: [ { scope: type, include: [berserk], modifiers: [ { stat: calm.value, flat: 5 } ] }, { include: [calm_down] } ] }"
            )
        );

        var dump = data.Dump();
        Assert.Contains("families.brute.traits.while[0]: when { has: fury, scope: faction }\n", dump);
        Assert.Contains("families.brute.traits.while[0].grants[0].scope: type\n", dump);
        Assert.Contains("families.brute.traits.while[0].grants[0].include: berserk\n", dump);
        Assert.Contains(
            "families.brute.traits.while[0].grants[0].modifiers:\nfamilies.brute.traits.while[0].grants[0].modifiers[0]:\nfamilies.brute.traits.while[0].grants[0].modifiers[0].stat: calm.value\nfamilies.brute.traits.while[0].grants[0].modifiers[0].flat: 500\n",
            dump
        );
        Assert.Contains("families.brute.traits.while[0].grants[1].scope: self\n", dump);
        Assert.Contains("families.brute.traits.while[0].grants[1].include: calm_down\n", dump);

        var line = Assert.Single(data.TraitTree(data.Find<FamilyEntry>("brute")));
        Assert.Equal("while: when { has: fury, scope: faction }", line.Text);
        // The type's block under a line naming it; the unit's own (self) directly below the `while`.
        Assert.Equal(["to type", "calm_down"], line.Children.AsValueEnumerable().Select(static c => c.Text).ToArray());
        Assert.Equal(
            ["modifiers: { stat: calm.value, flat: 5 }", "berserk"],
            line.Children[0].Children.AsValueEnumerable().Select(static c => c.Text).ToArray()
        );
    }

    [Fact]
    public void Baked_content_builds_every_form_of_while_the_YAML_does()
    {
        var text = Family(
                """
                { when: [ { is: units.grunt }, { any: [ { has: fury, scope: faction }, { min: tense, max: serene } ] }, { not: { stat: calm.value, below: 20, margin: 2 } }, { stat: grit.value, at_least: 50, scope: factions.orc } ], grants: [ { scope: type, include: [berserk], modifiers: [ { stat: calm.value, flat: 5 } ] }, { scope: factions.orc, include: [calm_down] } ] },
                { when: { max: tense }, grants: { scope: family, include: [calm_down] } }
                """.ReplaceLineEndings(" ")
            )
            // orc's grit at its scope: its average, with zones (decision 336).
            .Replace(
                "orc: { is: brute, traits: {} }",
                "orc: { is: brute, traits: {}, shared: { average: [ grit.value ] } }",
                StringComparison.Ordinal
            );
        var loaded = TestSims.Load(text);

        Assert.Equal(loaded.Dump(), BakeTests.Baked(loaded).Dump());
    }

    private static GameDataBuilder Builder() => new(LoumGame.Definition);

    [Fact]
    public void A_builders_while_leaves_one_truth_from_its_own_operations()
    {
        var builder = Builder();
        var traits = builder.Section<TraitEntry>(["berserk"]);
        var has = builder.Has(traits[0], WhileScope.Self);
        var grant = builder.Grant(WhileScope.Self, builder.Traits([], [traits[0]]));

        Assert.Throws<ArgumentException>(() => builder.While([has, has], [grant])); // two truths
        Assert.Throws<ArgumentException>(() => builder.While([builder.Not()], [grant])); // nothing to negate
        Assert.Throws<ArgumentException>(() => builder.While([has, builder.All(2)], [grant])); // two to combine, one there
        var other = Builder();
        var theirs = other.Has(other.Section<TraitEntry>(["x"])[0], WhileScope.Self); // valid on its own builder
        var foreign = Assert.Throws<ArgumentException>(() => builder.While([theirs], [grant]));
        Assert.StartsWith("An operation isn't this builder's", foreign.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.Any(0));
        Assert.NotNull(builder.While([has, builder.Not()], [grant]));
    }

    [Fact]
    public void A_builders_while_grants_only_what_can_be_gained_in_play()
    {
        var builder = Builder();
        var traits = builder.Section<TraitEntry>(["berserk"]);
        var has = builder.Has(traits[0], WhileScope.Self);
        var inner = builder.While([has], [builder.Grant(WhileScope.Self, builder.Traits([], [traits[0]]))]);

        Assert.Throws<ArgumentException>(() =>
            builder.Grant(WhileScope.Self, builder.Traits([builder.Trait(new MobileData { Speed = 2 })]))
        );
        Assert.Throws<ArgumentException>(() => builder.Grant(WhileScope.Self, builder.Traits([], [], [inner])));
        Assert.Throws<ArgumentException>(() => builder.Grant(WhileScope.Self, Builder().Traits([])));
        Assert.Throws<ArgumentException>(() => builder.While([has], [])); // no block
        Assert.Throws<ArgumentException>(() =>
            builder.Grant(Builder().Scope("faction"), builder.Traits([], [traits[0]]))
        ); // another builder's receiver
        Assert.Throws<ArgumentException>(() =>
            builder.While([has], [Builder().Grant(WhileScope.Self, Builder().Traits([]))])
        ); // another builder's
    }

    [Fact]
    public void A_builders_scope_is_a_declared_trait_or_a_template_it_owns()
    {
        var builder = Builder();
        var traits = builder.Section<TraitEntry>(["berserk"]);
        var factions = builder.Section<FactionEntry>(["orc"]);

        Assert.Throws<ArgumentException>(() => builder.Scope("clan"));
        Assert.Throws<ArgumentException>(() => builder.Scope(traits[0])); // a named trait isn't a template
        Assert.Throws<ArgumentException>(() => builder.Has(traits[0], Builder().Scope("faction"))); // another builder's
        Assert.Throws<ArgumentException>(() => builder.Zones(null, null, WhileScope.Self));
        Assert.NotNull(builder.Is(factions[0], builder.Scope("family")));
    }

    [Fact]
    public void A_section_names_a_scope_with_a_trait_of_its_own()
    {
        Assert.Throws<ArgumentException>(() => new SectionShape<TemplateEntry>("templates", false, [], scope: "self"));
        Assert.Throws<ArgumentException>(() => new SectionShape<TemplateEntry>("templates", false, [], scope: "Tier"));
        Assert.Throws<ArgumentException>(() =>
            DataShapes.Combine(
                new DataShapes([new SectionShape<TemplateEntry>("templates", false, [], scope: "tier")], []),
                new DataShapes([new SectionShape<ProbeEntry>("probes", false, [], scope: "tier")], [])
            )
        );
    }

    [Fact]
    public void A_threshold_on_a_planned_stat_leaves_its_while_out()
    {
        // Decision 169: new, not data, as a modifier on such a stat; the bake never names it.
        var load = Load(Family("{ when: { stat: combatant.attack, at_least: 5 }, grants: { include: [berserk] } }"));

        Assert.NotNull(load.Data);
        Assert.Contains(
            load.Diagnostics,
            static d => d.Severity == Severity.New && d.Message.Contains("combatant", StringComparison.Ordinal)
        );
        Assert.Empty(load.Data.TraitsOf(typeof(FamilyEntry), 0)!.Whiles); // !: the family writes `traits`
        Assert.Equal(load.Data.Dump(), BakeTests.Baked(load.Data).Dump());
    }

    [Fact]
    public void A_trait_reached_twice_brings_its_while_once()
    {
        var text = Base.Replace(
                "  calm_down: { modifiers: [ { stat: calm.value, percent: 5 } ] }",
                "  calm_down: { while: [ { when: { min: serene }, grants: { include: [berserk] } } ] }\n    left: { include: [calm_down] }\n    right: { include: [calm_down] }",
                StringComparison.Ordinal
            )
            .Replace("include: [ calm, grit ]", "include: [ calm, grit, left, right ]", StringComparison.Ordinal);

        Assert.Single(TestSims.Load(text).TraitsOf(typeof(UnitEntry), 0)!.Whiles); // !: the grunt writes `traits`
    }

    [Fact]
    public void A_grants_includes_are_expanded_with_their_modifiers()
    {
        var data = TestSims.Load(Family("{ when: { has: calm_down }, grants: { include: [berserk] } }"));

        var granted = Assert.Single(Rule(data).Grants).Traits.Baked;
        Assert.Equal(["{ stat: grit.value, flat: 10 }"], ModifierLines.Texts(data, granted));
    }

    [Theory]
    // Decision 218: what a condition reads counts, at any scope, and a grant's includes come with it.
    [InlineData(
        "{ when: { has: fury, scope: faction }, grants: { include: [fury] } }",
        "`fury` grants itself back through `while`s: fury → fury."
    )]
    [InlineData(
        "{ when: { has: berserk }, grants: { include: [calm_down] } }",
        "`berserk` grants itself back through `while`s: berserk → calm_down → berserk."
    )]
    public void A_while_granting_what_its_condition_reads_is_a_cycle(string item, string message)
    {
        var text = Family(item)
            .Replace(
                "calm_down: { modifiers: [ { stat: calm.value, percent: 5 } ] }",
                "calm_down: { include: [berserk] }",
                StringComparison.Ordinal
            );

        Assert.Contains(message, Errors(text));
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(9, true)]
    public void A_chain_deeper_than_eight_steps_is_refused(int steps, bool refused)
    {
        // Decision 223: c0 carries a `while` granting c1, c1 one granting c2, ... each read by the next.
        var traits = new System.Text.StringBuilder();
        for (var i = 0; i < steps; i++)
        {
            traits.Append(
                System.Globalization.CultureInfo.InvariantCulture,
                $"    c{i}: {{ while: [ {{ when: {{ has: c{i} }}, grants: {{ include: [c{i + 1}] }} }} ] }}\n"
            );
        }
        traits.Append(System.Globalization.CultureInfo.InvariantCulture, $"    c{steps}: {{}}\n");
        var text = Base.Replace("    fury: {", traits + "    fury: {", StringComparison.Ordinal);

        var errors = Errors(text)
            .AsValueEnumerable()
            .Where(static e => e.Contains("starts a chain", StringComparison.Ordinal))
            .ToArray();

        if (refused)
        {
            var chain = string.Join(" → ", ValueEnumerable.Range(0, steps + 1).Select(static i => $"c{i}").ToArray());
            Assert.Equal(
                [
                    $"`c0` starts a chain of {steps} `while` steps: {chain}. At most 8 settle in a tick (decision 223): shorten it.",
                ],
                errors
            );
        }
        else
        {
            Assert.Empty(errors);
        }
    }

    [Theory]
    // Decision 221: a grant pushing the stat it reads back out by more than the margin.
    [InlineData(
        "{ when: { stat: calm.value, at_least: 60, margin: 2 }, grants: { modifiers: [ { stat: calm.value, flat: -5 } ] } }",
        "`when { stat: calm.value, at_least: 60, margin: 2 }`: its grants move `calm.value` by -5 at 60, past its margin of 2: it would switch every tick (decision 221). Widen the margin or change the grant."
    )]
    [InlineData(
        "{ when: { stat: calm.value, at_least: 60, margin: 2 }, grants: { modifiers: [ { stat: calm.value, percent: -10 } ] } }",
        "`when { stat: calm.value, at_least: 60, margin: 2 }`: its grants move `calm.value` by -6 at 60, past its margin of 2: it would switch every tick (decision 221). Widen the margin or change the grant."
    )]
    [InlineData(
        "{ when: { not: { stat: calm.value, at_least: 60, margin: 2 } }, grants: { modifiers: [ { stat: calm.value, flat: 5 } ] } }",
        "`when { not: { stat: calm.value, at_least: 60, margin: 2 } }`: its grants move `calm.value` by 5 at 55, past its margin of 2: it would switch every tick (decision 221). Widen the margin or change the grant."
    )]
    [InlineData(
        "{ when: { stat: calm.value, below: 20 }, grants: { include: [calm_down] } }",
        "`when { stat: calm.value, below: 20 }`: its grants move `calm.value` by 0.95 at 19.05, past its margin of 0: it would switch every tick (decision 221). Widen the margin or change the grant."
    )] // calm_down's +5 %, through its include
    [InlineData(
        "{ when: { has: serene }, grants: { modifiers: [ { stat: calm.value, flat: -1 } ] } }",
        "`when { has: serene }`: its grants move `calm.value` by -1 at 60, past its margin of 0: it would switch every tick (decision 221). Widen the margin or change the grant."
    )] // a zone: its gauge's margin, none here
    [InlineData(
        "{ when: { max: tense }, grants: { modifiers: [ { stat: calm.value, flat: 1 } ] } }",
        "`when { max: tense }`: its grants move `calm.value` by 1 at 59, past its margin of 0: it would switch every tick (decision 221). Widen the margin or change the grant."
    )] // a range's upper end
    [InlineData(
        "{ when: { min: serene }, grants: { modifiers: [ { stat: calm.value, flat: -1 } ] } }",
        "`when { min: serene }`: its grants move `calm.value` by -1 at 60, past its margin of 0: it would switch every tick (decision 221). Widen the margin or change the grant."
    )] // a range's lower end
    [InlineData(
        "{ when: { not: { any: [ { stat: calm.value, at_least: 60, margin: 2 }, { has: fury } ] } }, grants: { modifiers: [ { stat: calm.value, flat: 5 } ] } }",
        "`when { not: { any: [{ stat: calm.value, at_least: 60, margin: 2 }, { has: fury }] } }`: its grants move `calm.value` by 5 at 55, past its margin of 2: it would switch every tick (decision 221). Widen the margin or change the grant."
    )] // `not any` is an `all` of `not`s: the threshold decides
    public void A_while_that_would_flicker_through_its_own_stat_is_refused(string item, string message) =>
        Assert.Contains(message, Errors(Family(item)));

    [Fact]
    public void A_grant_of_a_trait_a_sections_block_already_gives_doesnt_flicker()
    {
        // calm_down lifts calm by 5 %, past no margin: granted below 60 % by a `while` reading calm, it would
        // flicker, but every unit has it already through its section's block (decision 285), so
        // the grant adds nothing (decision 219).
        const string Item = "{ when: { stat: calm.value, below: 60 }, grants: { include: [calm_down] } }";
        var text = Family(Item)
            .Replace(
                "units:\n  types:",
                "units:\n  traits: { include: [calm_down] }\n  types:",
                StringComparison.Ordinal
            );

        Assert.DoesNotContain(
            Errors(text),
            static e => e.Contains("would switch every tick", StringComparison.Ordinal)
        );
        Assert.Contains(
            Errors(Family(Item)),
            static e => e.Contains("would switch every tick", StringComparison.Ordinal)
        ); // without the block, it does
    }

    [Theory]
    [InlineData(
        "{ when: { stat: calm.value, at_least: 60, margin: 2 }, grants: { modifiers: [ { stat: calm.value, flat: -1 } ] } }"
    )] // within the margin
    [InlineData(
        "{ when: { stat: calm.value, at_least: 60, margin: 2 }, grants: { modifiers: [ { stat: calm.value, flat: 5 } ] } }"
    )] // the same way
    [InlineData(
        "{ when: { stat: calm.value, at_least: 60 }, grants: { modifiers: [ { stat: calm.value.decay, percent: 50 } ] } }"
    )] // a decay: a slow loop
    [InlineData(
        "{ when: { stat: calm.value, at_least: 60 }, grants: { modifiers: [ { stat: grit.value, flat: -50 } ] } }"
    )] // another stat
    [InlineData(
        "{ when: { any: [ { stat: calm.value, at_least: 60 }, { has: fury } ] }, grants: { modifiers: [ { stat: calm.value, flat: -5 } ] } }"
    )] // another item may keep it
    [InlineData(
        "{ when: { stat: calm.value, at_least: 60 }, grants: { scope: faction, modifiers: [ { stat: calm.value, flat: -5 } ] } }"
    )] // another receiver
    [InlineData(
        "{ when: { not: [ { stat: calm.value, at_least: 60 }, { has: fury } ] }, grants: { modifiers: [ { stat: calm.value, flat: 5 } ] } }"
    )] // `not all` is an `any` of `not`s
    public void A_while_whose_grants_cant_make_it_flicker_is_accepted(string item) =>
        Assert.DoesNotContain(Errors(Family(item)), static e => e.Contains("decision 221", StringComparison.Ordinal));

    [Theory]
    [InlineData("", true)] // −3 % against a 2 % margin
    [InlineData("modifiers: [ { stat: calm.value, percent: -50 } ],", false)] // halved by the orcs' −50 %: −1.5 %
    public void The_holders_own_modifiers_on_the_stat_count_in_the_flicker_check(string orc, bool refused)
    {
        var text = Family(
                "{ when: { stat: calm.value, at_least: 30, margin: 2 }, grants: { modifiers: [ { stat: calm.value, flat: -3 } ] } }"
            )
            .Replace("orc: { is: brute, traits: {", $"orc: {{ is: brute, traits: {{ {orc}", StringComparison.Ordinal);

        Assert.Equal(
            refused,
            Errors(text).AsValueEnumerable().Any(static e => e.Contains("decision 221", StringComparison.Ordinal))
        );
    }

    [Fact]
    public void A_granted_trait_the_template_has_already_cant_make_it_flicker()
    {
        // Decision 219: the grunt includes calm_down, so granting it adds nothing to its calm.
        var text = Family("{ when: { stat: calm.value, below: 20 }, grants: { include: [calm_down] } }")
            .Replace("include: [ calm, grit ]", "include: [ calm, grit, calm_down ]", StringComparison.Ordinal);

        Assert.DoesNotContain(Errors(text), static e => e.Contains("decision 221", StringComparison.Ordinal));
    }

    [Fact]
    public void A_cycle_through_an_include_is_found_too()
    {
        // berserk's `while` grants rage, which includes berserk: berserk comes back through rage.
        var text = Base.Replace(
            "  berserk: { modifiers: [ { stat: grit.value, flat: 10 } ] }",
            "  berserk: { while: [ { when: { has: serene }, grants: { include: [rage] } } ] }\n    rage: { include: [berserk] }",
            StringComparison.Ordinal
        );

        var cycles = Errors(text)
            .AsValueEnumerable()
            .Where(static e => e.Contains("grants itself back", StringComparison.Ordinal))
            .ToArray();

        Assert.Single(cycles); // reported once, at the include closing it
    }

    [Theory]
    [InlineData(
        "[ { when: { has: berserk }, grants: [ { include: [berserk] }, { scope: clan } ] } ]",
        "`clan` isn't a scope"
    )]
    [InlineData(
        "[ { when: { has: berserk }, scope: faction, grants: {} } ]",
        "A receiver is written in its grants (decision 212)"
    )]
    [InlineData("[ { when: { has: berserk }, grants: [] } ]", "An empty list of grants")]
    [InlineData("[ { when: { has: berserk }, grants: [ x ] } ]", "`grants` is a block")]
    [InlineData("[ { when: { scope: faction }, grants: {} } ]", "One condition a map")]
    public void A_receiver_or_a_condition_wrong_on_its_own_is_an_error(string whiles, string error) =>
        Assert.Contains(
            Errors(
                Base.Replace(
                    "brute: { traits: {} }",
                    $"brute: {{ traits: {{ while: {whiles} }} }}",
                    StringComparison.Ordinal
                )
            ),
            e => e.StartsWith(error, StringComparison.Ordinal)
        );

    [Fact]
    public void A_one_block_section_names_no_scope_and_a_builder_scopes_no_named_trait()
    {
        Assert.Throws<ArgumentException>(() => new SectionShape<RuleSettings>("rules", true, [], scope: "rule"));
        var builder = Builder();
        var traits = builder.Section<TraitEntry>(["calm"]);
        Assert.Throws<ArgumentException>(() => builder.Scope(traits[0]));
    }

    [Fact]
    public void Stacks_is_decided_and_not_read_yet()
    {
        var load = Load(Family("{ when: { has: berserk }, grants: { include: [berserk], stacks: 5 } }"));

        Assert.Contains(
            load.Diagnostics,
            static d => d.Severity == Severity.New && d.Message == "`stacks` is decided (decision 211) and not read yet"
        );
    }
}
