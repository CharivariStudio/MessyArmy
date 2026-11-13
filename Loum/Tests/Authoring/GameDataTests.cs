using Loum.Authoring;
using Loum.Values;

namespace Loum.Tests.Authoring;

/// <summary>
/// The one reader (decision 88) on this assembly's declarations (TestData.cs): fields, ids, traits,
/// units, bounds, checks, and what has no code yet.
/// </summary>
public sealed class GameDataTests
{
    private const string Base = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: {} }
            worker: { traits: {} }
        factions:
          types:
            orc: { is: brute, traits: {} }
            goblin: { is: worker, traits: {} }
        """;

    private static readonly string Assets = Path.Combine(Path.GetTempPath(), "loum-no-assets"); // never written: no test here has assets

    private static DataLoad Load(params string[] texts) =>
        GameData.Load(
            [("base.yaml", Base), .. texts.AsValueEnumerable().Select((text, i) => ($"f{i}.yaml", text))],
            LoumGame.Definition,
            Assets
        );

    private static GameData Data(params string[] texts)
    {
        var load = Load(texts);
        Assert.DoesNotContain(load.Diagnostics, d => d.Severity == Severity.Error);
        Assert.NotNull(load.Data);
        return load.Data;
    }

    private static Diagnostic Only(Severity severity, params string[] texts) =>
        Assert.Single(Load(texts).Diagnostics, d => d.Severity == severity);

    private static Id<T> Find<T>(GameData data, string key)
        where T : struct, ISectionData<T>
    {
        Assert.True(data.TryFind<T>(key, out var id));
        return id;
    }

    [Fact]
    public void Each_entry_is_read_into_its_struct_with_its_chain()
    {
        var data = Data("units:\n  types:\n    grunt: { is: orc, traits: {}, cost: 3 }\n");

        var grunt = data.Entry(Find<UnitEntry>(data, "grunt"));
        Assert.Equal("orc", data.Key(grunt.Is));
        Assert.Equal(3, grunt.Cost);
        Assert.Equal("brute", data.Key(data.Entry(grunt.Is).Is));
    }

    [Fact]
    public void An_entry_is_always_the_same_id_object()
    {
        var data = Data("units:\n  types:\n    a: { is: orc, traits: {} }\n    b: { is: orc, traits: {} }\n");

        Assert.Same(data.Entry(Find<UnitEntry>(data, "a")).Is, data.Entry(Find<UnitEntry>(data, "b")).Is);
        Assert.Same(Find<FactionEntry>(data, "orc"), data.Entry(Find<UnitEntry>(data, "a")).Is);
    }

    [Fact]
    public void Entries_come_in_the_order_of_their_ids()
    {
        var data = Data("units:\n  types:\n    zed: { is: orc, traits: {} }\n    abe: { is: orc, traits: {} }\n");

        Assert.Equal(0, Find<UnitEntry>(data, "abe").Index);
        Assert.Equal(1, Find<UnitEntry>(data, "zed").Index);
    }

    [Fact]
    public void An_optional_field_not_written_is_null()
    {
        var data = Data("units:\n  types:\n    grunt: { is: orc, traits: {} }\n");

        var grunt = data.Entry(Find<UnitEntry>(data, "grunt"));
        Assert.Null(grunt.Rival);
        Assert.Null(grunt.Cost);
    }

    [Fact]
    public void A_required_field_not_written_is_an_error_at_the_entry()
    {
        var error = Only(Severity.Error, "units:\n  types:\n    grunt: { traits: {} }\n");

        Assert.Equal(("f0.yaml", 3), (error.Range.File, error.Range.Line));
        Assert.Equal("`units.grunt` needs `is`.", error.Message);
    }

    [Fact]
    public void An_id_not_in_its_section_is_an_error_with_a_hint()
    {
        var error = Only(Severity.Error, "units:\n  types:\n    grunt: { is: orx, traits: {} }\n");

        Assert.Equal("`orx` isn't in `factions`: did you mean `orc`?", error.Message);
        Assert.Equal((3, 18), (error.Range.Line, error.Range.Column));
    }

    [Fact]
    public void A_field_without_code_is_new_with_a_hint()
    {
        var item = Only(Severity.New, "units:\n  types:\n    grunt: { is: orc, traits: {}, cots: 3 }\n");

        Assert.Equal("`units.grunt.cots` isn't implemented yet: did you mean `cost`?", item.Message);
        Assert.Equal("units.cots", item.Subject);
    }

    [Fact]
    public void A_trait_without_code_is_new()
    {
        var item = Only(
            Severity.New,
            "units:\n  types:\n    grunt: { is: orc, traits: { destructible: { health: 5 } } }\n"
        );

        Assert.Equal("`destructible` isn't implemented yet", item.Message);
    }

    [Fact]
    public void A_trait_outside_its_sections_is_new_and_says_where_it_goes()
    {
        var item = Only(Severity.New, "factions:\n  types:\n    troll: { is: brute, traits: { needs: {} } }\n");

        Assert.Equal("`needs` on `factions` isn't implemented yet (it's on `units`)", item.Message);
    }

    [Fact]
    public void A_keyed_trait_holds_one_value_per_key_in_design_units_converted()
    {
        var data = Data(
            "units:\n  types:\n    grunt:\n      is: orc\n      traits:\n        needs:\n          sleep: { start: 50 }\n          hunger: { start: 100, decay: { amount: 0.5, every: 5s } }\n"
        );

        var needs = data.Entry(Find<UnitEntry>(data, "grunt")).Traits.Keyed<NeedData>();
        Assert.Equal(["hunger", "sleep"], data.Keys<NeedData>());
        Assert.Equal("hunger", data.Key(needs[0].Key));
        Assert.Equal(10_000, needs[0].Data.Start);
        Assert.Equal(new Rate(50, 100), needs[0].Data.Decay);
        Assert.Null(needs[1].Data.Decay);
    }

    [Fact]
    public void Keys_are_numbered_across_all_the_data()
    {
        var data = Data(
            "units:\n  types:\n    a: { is: orc, traits: { needs: { joy: { start: 1 } } } }\n    b: { is: orc, traits: { needs: { anger: { start: 1 } } } }\n"
        );

        Assert.Equal("anger", data.Key(data.Entry(Find<UnitEntry>(data, "b")).Traits.Keyed<NeedData>()[0].Key));
        Assert.Equal("joy", data.Key(data.Entry(Find<UnitEntry>(data, "a")).Traits.Keyed<NeedData>()[0].Key));
    }

    private static TraitBlock GruntTraits(string traits) =>
        Data($"units:\n  types:\n    grunt: {{ is: orc, traits: {traits} }}\n") is var data
            ? data.Entry(Find<UnitEntry>(data, "grunt")).Traits
            : default;

    [Fact]
    public void A_trait_with_one_value_is_read_with_TryGet()
    {
        Assert.True(GruntTraits("{ mobile: { speed: 2 } }").TryGet<MobileData>(out var mobile));
        Assert.Equal(2, mobile.Speed);
    }

    [Fact]
    public void A_trait_not_written_is_absent()
    {
        Assert.False(GruntTraits("{ mobile: { speed: 2 } }").Has<NeedData>());
    }

    [Fact]
    public void A_trait_with_one_value_has_no_keys()
    {
        var traits = GruntTraits("{ mobile: { speed: 2 } }");

        Assert.Throws<InvalidOperationException>(() => traits.Keyed<MobileData>());
    }

    [Fact]
    public void A_value_outside_its_bounds_is_an_error_in_design_units()
    {
        var error = Only(
            Severity.Error,
            "units:\n  types:\n    grunt: { is: orc, traits: { needs: { joy: { start: 150 } } } }\n"
        );

        Assert.Equal("`start` is 150: it's between 0 and 100.", error.Message);
    }

    [Fact]
    public void An_exclusive_bound_refuses_the_bound_itself()
    {
        var error = Only(
            Severity.Error,
            "units:\n  types:\n    grunt: { is: orc, traits: { needs: { joy: { start: 1, decay: { amount: 0, every: 1s } } } } }\n"
        );

        Assert.Equal("`amount` is 0: it's more than 0.", error.Message);
    }

    [Fact]
    public void A_value_that_isnt_a_whole_number_of_sim_units_is_an_error()
    {
        var error = Only(
            Severity.Error,
            "units:\n  types:\n    grunt: { is: orc, traits: { needs: { joy: { start: 0.333 } } } }\n"
        );

        Assert.Equal("`start` is 0.333: write a % with at most two decimals.", error.Message);
    }

    [Theory]
    [InlineData("0.33s", "isn't a whole number of ticks")]
    [InlineData("0s", "a period is at least one tick")]
    [InlineData("soon", "is a duration")]
    [InlineData("\uFF13\uFF10s", "is a duration")] // full-width digits: not a number .NET parses
    [InlineData("99999999999999999999999999999s", "is a duration")] // past what a decimal holds
    [InlineData("9999999999999999999999999999m", "is a duration")] // in seconds, past what a decimal holds
    [InlineData("1000000000000000000s", "that's past what the sim holds")] // past a long in ticks
    public void A_period_is_a_whole_number_of_ticks(string every, string expected)
    {
        var error = Only(
            Severity.Error,
            $"units:\n  types:\n    grunt: {{ is: orc, traits: {{ needs: {{ joy: {{ start: 1, decay: {{ amount: 1, every: {every} }} }} }} }} }}\n"
        );

        Assert.Contains(expected, error.Message);
    }

    [Theory]
    [InlineData( // in %: past a long once in basis points
        "units:\n  types:\n    grunt: { is: orc, traits: { needs: { joy: { start: 1, decay: { amount: 100000000000000000, every: 1s } } } } }\n",
        "`amount` is 100000000000000000: that's past what the sim holds, 92233720368547758.07 % either way."
    )]
    [InlineData( // a plain number past a long
        "units:\n  types:\n    grunt: { is: orc, traits: {}, cost: 10000000000000000000 }\n",
        "`cost` is 10000000000000000000: that's past what the sim holds, 9223372036854775807 either way."
    )]
    public void A_number_past_what_the_sim_holds_is_an_error(string yaml, string expected) =>
        Assert.Equal(expected, Only(Severity.Error, yaml).Message);

    [Fact]
    public void A_quoted_number_is_text_and_an_error()
    {
        Assert.Equal(
            "`cost` is a number, not text: remove the quotes.",
            Only(Severity.Error, "units:\n  types:\n    grunt: { is: orc, traits: {}, cost: \"3\" }\n").Message
        );
    }

    [Fact]
    public void Sim_is_kept()
    {
        Assert.Equal(20, Data().Settings<SimSettings>().TicksPerSecond);
    }

    [Fact]
    public void Sim_is_read_first_whichever_file_holds_it()
    {
        var load = GameData.Load(
            [
                (
                    "a.yaml",
                    "units:\n  types:\n    grunt: { is: orc, traits: { needs: { joy: { start: 1, decay: { amount: 1, every: 1s } } } } }\n"
                        + "factions:\n  types:\n    orc: { is: brute, traits: {} }\nfamilies:\n  types:\n    brute: { traits: {} }\n"
                ),
                ("z.yaml", "sim: { ticks_per_second: 10 }\n"),
            ],
            LoumGame.Definition,
            Assets
        );

        Assert.NotNull(load.Data);
        Assert.True(load.Data.TryFind<UnitEntry>("grunt", out var grunt));
        Assert.Equal(10, load.Data.Entry(grunt).Traits.Keyed<NeedData>()[0].Data.Decay?.Every);
    }

    [Fact]
    public void An_unknown_key_in_a_rate_is_new_under_its_field()
    {
        var item = Only(
            Severity.New,
            "units:\n  types:\n    grunt: { is: orc, traits: { needs: { joy: { start: 1, decay: { amount: 1, every: 1s, amout: 2 } } } } }\n"
        );

        Assert.Equal("needs.decay.amout", item.Subject);
    }

    [Fact]
    public void A_field_written_with_nothing_is_not_written()
    {
        var data = Data("units:\n  types:\n    grunt: { is: orc, traits: {}, cost: ~ }\n");

        Assert.Null(data.Entry(Find<UnitEntry>(data, "grunt")).Cost);
    }

    [Fact]
    public void A_required_field_written_with_nothing_is_an_error()
    {
        Assert.Equal(
            "`units.grunt` needs `is`.",
            Only(Severity.Error, "units:\n  types:\n    grunt: { is: ~, traits: {} }\n").Message
        );
    }

    [Fact]
    public void An_id_from_another_load_is_refused()
    {
        var first = Data("units:\n  types:\n    grunt: { is: orc, traits: {} }\n");
        var second = Data("units:\n  types:\n    grunt: { is: orc, traits: {} }\n");

        Assert.Throws<InvalidOperationException>(() => second.Key(Find<UnitEntry>(first, "grunt")));
    }

    [Fact]
    public void Sim_written_as_a_value_is_one_error_not_also_missing()
    {
        var load = GameData.Load(
            [
                (
                    "a.yaml",
                    "sim: 20\nunits: { types: { grunt: { is: orc, traits: {} } } }\n"
                        + "factions: { types: { orc: { is: brute, traits: {} } } }\n"
                        + "families: { types: { brute: { traits: {} } } }\n"
                ),
            ],
            LoumGame.Definition,
            Assets
        );

        var error = Assert.Single(load.Diagnostics);
        Assert.Equal("`sim` is a map of fields.", error.Message);
        Assert.Null(load.Data);
    }

    [Fact]
    public void Without_sim_the_data_is_an_error_and_durations_are_not_reported_again()
    {
        var load = GameData.Load(
            [
                (
                    "a.yaml",
                    "units:\n  types:\n    grunt: { is: orc, traits: { needs: { joy: { start: 1, decay: { amount: 1, every: 0.33s } } } } }\n"
                        + "factions:\n  types:\n    orc: { is: brute, traits: {} }\nfamilies:\n  types:\n    brute: { traits: {} }\n"
                ),
            ],
            LoumGame.Definition,
            Assets
        );

        var error = Assert.Single(load.Diagnostics);
        Assert.Equal("No file writes `sim:`, which needs `ticks_per_second`.", error.Message);
        Assert.Null(load.Data);
    }

    [Fact]
    public void A_chain_that_comes_back_is_an_error_on_each_entry_of_it()
    {
        var load = Load("templates:\n  types:\n    a: { is: b }\n    b: { is: a }\n    c: { is: a }\n");

        Assert.Equal(
            ["`a` is in its own `is` chain: a → b → a.", "`b` is in its own `is` chain: b → a → b."],
            load.Diagnostics.AsValueEnumerable().Select(d => d.Message).ToArray()
        );
    }

    [Fact]
    public void An_id_map_is_in_the_order_of_its_ids()
    {
        var data = Data(
            "units:\n  types:\n    b: { is: troll, traits: {} }\n    a: { is: troll, traits: {} }\nfactions:\n  types:\n    troll: { is: brute, traits: {}, recruits: { b: 1, a: 2 } }\n"
        );

        var recruits = data.Entry(Find<FactionEntry>(data, "troll")).Recruits;
        Assert.NotNull(recruits);
        Assert.Equal(
            [("a", 2L), ("b", 1L)],
            recruits.Items.AsValueEnumerable().Select(pair => (data.Key(pair.Id), pair.Value)).ToArray()
        );
    }

    [Fact]
    public void An_id_map_value_outside_its_bounds_is_an_error()
    {
        var error = Only(
            Severity.Error,
            "units:\n  types:\n    a: { is: orc, traits: {} }\nfactions:\n  types:\n    troll: { is: brute, traits: {}, recruits: { a: 0 } }\n"
        );

        Assert.Equal("`a` is 0: it's at least 1.", error.Message);
    }

    [Fact]
    public void A_games_check_reports_at_the_id_it_is_about()
    {
        var load = Load(
            "units:\n  types:\n    grunt: { is: orc, traits: {} }\nfactions:\n  types:\n    troll: { is: brute, traits: {}, recruits: { grunt: 3 } }\n"
        );

        var error = Assert.Single(load.Diagnostics);
        Assert.Equal("`grunt` isn't a `troll`.", error.Message);
        Assert.Equal((6, 49), (error.Range.Line, error.Range.Column));
        Assert.Null(load.Data);
    }

    [Fact]
    public void A_games_check_doesnt_run_on_data_with_errors()
    {
        var load = Load(
            "units:\n  types:\n    grunt: { is: zz, traits: {} }\nfactions:\n  types:\n    troll: { is: brute, traits: {}, recruits: { grunt: 3 } }\n"
        );

        Assert.Equal("`zz` isn't in `factions`.", Assert.Single(load.Diagnostics).Message);
    }

    [Fact]
    public void A_one_block_sections_check_runs_once_and_reports_at_its_key_whatever_it_names()
    {
        var load = Load(
            "units:\n  types:\n    grunt: { is: orc, traits: {} }\n    scout: { is: orc, traits: {} }\n    brawler: { is: orc, traits: {} }\n",
            "\n\nrules:\n  leader: grunt\n  garrison: { grunt: 1, scout: 2, brawler: 1 }\n"
        );

        Assert.Null(load.Data);
        Assert.Equal(
            [("`grunt` leads: it isn't in the garrison too.", 3), ("`grunt` leads 3 kinds: at most 2.", 3)],
            load.Diagnostics.AsValueEnumerable().Select(static d => (d.Message, d.Range.Line)).ToArray()
        );
        Assert.All(load.Diagnostics, static d => Assert.Equal(("f1.yaml", 1), (d.Range.File, d.Range.Column)));
    }

    [Fact]
    public void A_one_block_sections_check_passes_what_holds()
    {
        var data = Data(
            "units:\n  types:\n    grunt: { is: orc, traits: {} }\n    scout: { is: orc, traits: {} }\n",
            "rules: { leader: grunt, garrison: { scout: 2 } }\n"
        );

        Assert.Equal(1, data.Settings<RuleSettings>().Garrison?.Count);
    }

    [Fact]
    public void A_one_block_sections_check_doesnt_run_on_data_with_errors()
    {
        var load = Load(
            "units:\n  types:\n    grunt: { is: zz, traits: {} }\n",
            "rules: { leader: grunt, garrison: { grunt: 1 } }\n"
        );

        Assert.Equal("`zz` isn't in `factions`.", Assert.Single(load.Diagnostics).Message);
    }

    [Fact]
    public void A_one_block_section_takes_a_blocks_check_and_a_section_of_entries_an_entrys()
    {
        static void Block(in RuleSettings rules, DataCheck check) { }
        static void Entry(in RuleSettings rules, Id<RuleSettings> self, DataCheck check) { }

        Assert.Throws<ArgumentException>(() => new SectionShape<RuleSettings>("rules", single: true, [], check: Entry));
        Assert.Throws<ArgumentException>(() =>
            new SectionShape<RuleSettings>("rules", single: false, [], blockCheck: Block)
        );
        _ = new SectionShape<RuleSettings>("rules", single: true, [], blockCheck: Block);
        _ = new SectionShape<RuleSettings>("rules", single: false, [], check: Entry);
    }

    [Fact]
    public void A_check_naming_an_id_in_a_field_holding_none_is_refused()
    {
        var error = Assert.Throws<ArgumentException>(() => Load("probes:\n  types:\n    p: { no_ids: 1 }\n"));

        Assert.Contains("ProbeEntry.NoIds doesn't hold ids of ProbeEntry", error.Message);
    }

    [Fact]
    public void A_check_naming_an_id_of_another_section_is_refused()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            Load(
                "units:\n  types:\n    grunt: { is: orc, traits: {} }\nprobes:\n  types:\n    p: { units: { grunt: 1 } }\n"
            )
        );

        Assert.Contains("ProbeEntry.Units doesn't hold ids of ProbeEntry", error.Message);
    }

    [Fact]
    public void A_check_naming_a_member_the_entry_lacks_is_refused()
    {
        var error = Assert.Throws<ArgumentException>(() => Load("probes:\n  types:\n    p: { misnamed: 1 }\n"));

        Assert.Contains("ProbeEntry has no data field `Misnamd`", error.Message);
    }

    [Fact]
    public void Two_declarations_of_one_key_are_refused()
    {
        var error = Assert.Throws<ArgumentException>(() => DataShapes.Combine(LoumData.Shapes, LoumData.Shapes));

        Assert.Contains("declared by both", error.Message);
    }
}
