using Loum.Authoring;
using Loum.Tests.Core;

namespace Loum.Tests.Authoring;

/// <summary>
/// Blocks nested in a trait (decision 501): read with their own fields; merged field by field down a chain as a
/// trait's own are (decision 292), a map inside one key by key (decision 293), a block inside one likewise; two
/// includes colliding on a field inside one, never on the block (decision 298); a required field inside one checked
/// once merged, only where the block is written, and as read in a line; a stat naming none inside one left unset, a
/// required one leaving its line out; a key without code new by its path; the dump, the bake, the builder and a line's
/// text keeping what each level writes.
/// </summary>
public sealed class BlockDataTests
{
    // The brutes' work needs 10 points, 5 wood and a tier 2 with a bonus of 1; every unit's, a grunt's crew; the
    // grunt's own, 2 stone and a bonus of 3. The grunt holds hunger, a stat to name.
    private const string Base = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: { works: { needs: { points: 10, goods: { wood: 5 }, tier: { level: 2, bonus: 1 } } } } }
        factions:
          types:
            orc: { is: brute, traits: {} }
        units:
          traits:
            works: { needs: { crew: { grunt: 1 } } }
          types:
            grunt: { is: orc, traits: { include: [ hunger ], works: { pace: 3, needs: { goods: { stone: 2 }, tier: { bonus: 3 } } } } }
            shaman: { is: orc, traits: {} }
        traits:
          types:
            hunger: { stats: { value: { start: 100, max: 100 } } }
        """;

    private static readonly GameData Loaded = TestSims.Load(Base);

    private static DataLoad Load(string text) =>
        GameData.Load([("data.yaml", text)], LoumGame.Definition, Path.Combine(Path.GetTempPath(), "loum-no-assets"));

    private static Diagnostic[] Of(string text, Severity severity) =>
        Load(text).Diagnostics.AsValueEnumerable().Where(d => d.Severity == severity).ToArray();

    private static string[] Messages(string text, Severity severity) =>
        Of(text, severity).AsValueEnumerable().Select(static d => d.Message).ToArray();

    // The data a load with warnings only still makes.
    private static GameData WithWarnings(string text)
    {
        var load = Load(text);
        Assert.Empty(load.Diagnostics.AsValueEnumerable().Where(static d => d.Severity == Severity.Error).ToArray());
        Assert.NotNull(load.Data);
        return load.Data;
    }

    private static WorkData Works(GameData data, string unit)
    {
        Assert.True(data.Entry(data.Find<UnitEntry>(unit)).Traits.TryGet<WorkData>(out var works));
        return works;
    }

    private static IReadOnlyList<DrillData> Drills(GameData data, string unit) =>
        data.Entry(data.Find<UnitEntry>(unit)).Traits.Lines<DrillData>();

    private static (string, long)[] Crew(GameData data, NeedsBlock needs) =>
        needs.Crew!.Items.ToArray().AsValueEnumerable().Select(i => (data.Key(i.Id), i.Value)).ToArray(); // !: written

    // The grunt's drills, written in place of its include.
    private static string WithDrills(string drills) =>
        Base.Replace("include: [ hunger ],", $"include: [ hunger ], drills: {drills},", StringComparison.Ordinal);

    // Two named traits, and the shaman including both.
    private static string WithIncludes(string first, string second) =>
        Base.Replace(
                "shaman: { is: orc, traits: {} }",
                "shaman: { is: orc, traits: { include: [ steady, eager ] } }",
                StringComparison.Ordinal
            )
            .Replace(
                "    hunger: { stats:",
                $"    steady: {{ works: {{ needs: {first} }} }}\n    eager: {{ works: {{ needs: {second} }} }}\n    hunger: {{ stats:",
                StringComparison.Ordinal
            );

    [Fact]
    public void A_block_is_read_with_its_own_fields()
    {
        var needs = Works(Loaded, "shaman").Needs!.Value; // !: written

        Assert.Equal(10, needs.Points);
        Assert.Equal([("wood", 5L)], needs.Goods!.Items.ToArray()); // !: written
        Assert.Equal([("grunt", 1L)], Crew(Loaded, needs));
        Assert.Equal((2L, 1L), (needs.Tier!.Value.Level, needs.Tier.Value.Bonus)); // !: written
    }

    [Fact]
    public void A_block_written_in_part_at_several_levels_merges_field_by_field()
    {
        var works = Works(Loaded, "grunt");
        var needs = works.Needs!.Value; // !: written

        Assert.Equal(3, works.Pace); // its own, beside the block
        Assert.Equal(10, needs.Points); // its family's
        Assert.Equal([("grunt", 1L)], Crew(Loaded, needs)); // the units' block's
        // A map inside a block merges key by key (decision 293): its family's wood, its own stone after.
        Assert.Equal([("wood", 5L), ("stone", 2L)], needs.Goods!.Items.ToArray()); // !: written
        // A block inside a block too: its family's level, its own bonus.
        Assert.Equal((2L, 3L), (needs.Tier!.Value.Level, needs.Tier.Value.Bonus)); // !: written
    }

    [Fact]
    public void A_field_a_nearer_level_writes_again_wins()
    {
        var data = TestSims.Load(
            Base.Replace("needs: { goods:", "needs: { points: 20, goods:", StringComparison.Ordinal)
        );

        Assert.Equal(20, Works(data, "grunt").Needs!.Value.Points); // !: written
        Assert.Equal(10, Works(data, "shaman").Needs!.Value.Points); // !: written
    }

    [Fact]
    public void Two_includes_writing_different_fields_of_one_block_dont_collide()
    {
        var text = WithIncludes("{ goods: { iron: 1 } }", "{ tier: { level: 5 } }");

        Assert.Empty(Of(text, Severity.Error));
        var needs = Works(TestSims.Load(text), "shaman").Needs!.Value; // !: written
        Assert.Equal([("wood", 5L), ("iron", 1L)], needs.Goods!.Items.ToArray()); // !: written
        Assert.Equal((5L, 1L), (needs.Tier!.Value.Level, needs.Tier.Value.Bonus)); // !: written
    }

    [Fact]
    public void Two_includes_writing_one_field_inside_a_block_collide_on_it()
    {
        Assert.Equal(
            [
                "`steady` and `eager` both write `works.needs.tier.level`: write it in the entry itself, which wins over its includes.",
            ],
            Messages(WithIncludes("{ tier: { level: 4 } }", "{ tier: { level: 5 } }"), Severity.Error)
        );
    }

    [Fact]
    public void A_required_field_inside_a_block_is_needed_once_merged_where_the_block_is_written()
    {
        // No level writes the points: the grunt's block, merged, still lacks them.
        Assert.Contains(
            "`units.grunt`'s `works.needs` needs `points`: no level of its chain writes it (decision 292).",
            Messages(Base.Replace("points: 10, ", "", StringComparison.Ordinal), Severity.Error)
        );
        // A tier written with no level anywhere.
        Assert.Contains(
            "`units.grunt`'s `works.needs.tier` needs `level`: no level of its chain writes it (decision 292).",
            Messages(Base.Replace("level: 2, ", "", StringComparison.Ordinal), Severity.Error)
        );
    }

    [Fact]
    public void An_optional_block_written_nowhere_needs_nothing()
    {
        var data = TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families:
              types:
                brute: { traits: { works: { pace: 1 } } }
            factions:
              types:
                orc: { is: brute, traits: {} }
            units:
              types:
                grunt: { is: orc, traits: {} }
            """
        );

        Assert.Null(Works(data, "grunt").Needs);
    }

    [Fact]
    public void A_block_in_a_line_missing_a_required_field_is_an_error()
    {
        // A line takes nothing from further up (decision 318): its block's required fields are checked as read.
        Assert.Equal(
            ["`drills.tier` needs `level`."],
            Messages(WithDrills("[ { reps: 2, tier: { bonus: 1 } } ]"), Severity.Error)
        );
    }

    [Fact]
    public void A_block_in_a_line_is_read_whole()
    {
        var data = TestSims.Load(
            WithDrills("[ { reps: 2, tier: { level: 1, bonus: 1 } }, { reps: 3, tier: { level: 4 } } ]")
        );

        Assert.Equal(
            [(1L, (long?)1L), (4L, null)],
            Drills(data, "grunt")
                .AsValueEnumerable()
                .Select(static l => (l.Tier!.Value.Level, l.Tier.Value.Bonus))
                .ToArray() // !: written
        );
    }

    [Fact]
    public void A_line_whose_block_names_no_stat_in_a_required_field_is_left_out_whole()
    {
        var text = WithDrills("[ { reps: 1, aim: { path: hunger.vlaue } }, { reps: 2, aim: { path: hunger.value } } ]");

        Assert.Equal(
            ["`hunger.vlaue` isn't a stat: did you mean `hunger.value`? This drill is left out (decision 281)."],
            Messages(text, Severity.Warning)
        );
        var drill = Assert.Single(Drills(WithWarnings(text), "grunt"));
        Assert.Equal((2L, "hunger.value"), (drill.Reps, drill.Aim!.Value.Path.ToString())); // !: written
    }

    [Fact]
    public void A_stat_inside_a_block_naming_none_is_left_unset_the_rest_kept()
    {
        var text = Base.Replace("needs: { goods:", "needs: { watched: hunger.vlaue, goods:", StringComparison.Ordinal);

        Assert.Equal(
            ["`hunger.vlaue` isn't a stat: did you mean `hunger.value`? This field is left out (decision 281)."],
            Messages(text, Severity.Warning)
        );
        var needs = Works(WithWarnings(text), "grunt").Needs!.Value; // !: written
        Assert.Null(needs.Watched);
        Assert.Equal([("wood", 5L), ("stone", 2L)], needs.Goods!.Items.ToArray()); // !: written
    }

    [Fact]
    public void A_stat_inside_a_block_naming_one_is_read()
    {
        var text = Base.Replace("needs: { goods:", "needs: { watched: hunger.value, goods:", StringComparison.Ordinal);

        Assert.Equal("hunger.value", Works(TestSims.Load(text), "grunt").Needs!.Value.Watched?.ToString()); // !: written
    }

    [Fact]
    public void An_optional_block_emptied_by_unbinding_is_unset()
    {
        // The grunt's block writes only a stat naming none: left writing nothing, it's as if never written (decision 306).
        var data = WithWarnings(
            """
            sim: { ticks_per_second: 20 }
            families:
              types:
                brute: { traits: { works: { pace: 1 } } }
            factions:
              types:
                orc: { is: brute, traits: {} }
            units:
              types:
                grunt: { is: orc, traits: { include: [ hunger ], works: { needs: { watched: hunger.vlaue } } } }
            traits:
              types:
                hunger: { stats: { value: { start: 100, max: 100 } } }
            """
        );

        Assert.Null(Works(data, "grunt").Needs);
        Assert.DoesNotContain("units.grunt.traits.works.needs", data.Dump(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{ watch: hunger.vlaue }")] // its only field left out (decision 306)
    public void A_required_block_writing_no_field_takes_them_all_from_further_up(string opts)
    {
        var text = Base.Replace(
                "brute: { traits: {",
                "brute: { traits: { tasks: { opts: { extra: 2 } },",
                StringComparison.Ordinal
            )
            .Replace(
                "include: [ hunger ],",
                $"include: [ hunger ], tasks: {{ pace: 1, opts: {opts} }},",
                StringComparison.Ordinal
            );

        var data = WithWarnings(text);

        Assert.True(data.Entry(data.Find<UnitEntry>("grunt")).Traits.TryGet<TaskData>(out var tasks));
        Assert.Equal((1L, 2L), (tasks.Pace, tasks.Opts.Extra));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{ watch: hunger.vlaue }")]
    public void A_required_block_in_a_line_writing_no_field_is_kept_and_baked(string opts)
    {
        var data = WithWarnings(
            Base.Replace(
                "include: [ hunger ],",
                $"include: [ hunger ], routines: [ {{ reps: 1, opts: {opts} }} ],",
                StringComparison.Ordinal
            )
        );

        var routine = Assert.Single(data.Entry(data.Find<UnitEntry>("grunt")).Traits.Lines<RoutineData>());
        Assert.Equal((1L, null), (routine.Reps, routine.Opts.Extra));
        Assert.Equal(data.Dump(), BakeTests.Baked(data).Dump());
    }

    [Fact]
    public void A_key_inside_a_block_without_code_is_new_by_its_path()
    {
        var item = Assert.Single(
            Of(Base.Replace("needs: { crew:", "needs: { crews: 1, crew:", StringComparison.Ordinal), Severity.New),
            static d => d.Subject.StartsWith("works.needs", StringComparison.Ordinal)
        );

        Assert.Equal("works.needs.crews", item.Subject);
        Assert.Contains(
            "`works.needs.crews` isn't implemented yet: did you mean `crew`?",
            item.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_block_whose_keys_all_have_no_code_writes_nothing()
    {
        // The units' block writes only a key without code: the shaman's crew comes from nowhere.
        var data = TestSims.Load(
            Base.Replace("needs: { crew: { grunt: 1 } }", "needs: { crews: 1 }", StringComparison.Ordinal)
        );

        Assert.Null(Works(data, "shaman").Needs!.Value.Crew); // !: its family writes the block
    }

    [Fact]
    public void A_key_naming_no_entry_inside_a_block_is_left_out_at_its_line()
    {
        // As in a trait's own map (decision 281): a warning, the key left out.
        var text = Base.Replace("crew: { grunt: 1 }", "crew: { gruntt: 1 }", StringComparison.Ordinal);
        var warning = Assert.Single(Of(text, Severity.Warning));

        Assert.Equal(
            "`gruntt` isn't in `units`: did you mean `grunt`? This key is left out (decision 281).",
            warning.Message
        );
        Assert.Equal(10, warning.Range.Line);
        Assert.Empty(Of(text, Severity.Error));
    }

    [Fact]
    public void A_value_out_of_bounds_inside_a_block_is_an_error_at_its_line()
    {
        var error = Assert.Single(
            Of(Base.Replace("crew: { grunt: 1 }", "crew: { grunt: 0 }", StringComparison.Ordinal), Severity.Error)
        );

        Assert.Contains("at least 1", error.Message, StringComparison.Ordinal);
        Assert.Equal(10, error.Range.Line);
    }

    [Fact]
    public void The_dump_shows_only_the_fields_each_level_writes_inside_a_block()
    {
        var dump = Loaded.Dump();

        Assert.Contains("units.grunt.traits.works.needs.tier.bonus: 3\n", dump, StringComparison.Ordinal);
        Assert.DoesNotContain("units.grunt.traits.works.needs.points", dump, StringComparison.Ordinal);
        Assert.DoesNotContain("units.grunt.traits.works.needs.tier.level", dump, StringComparison.Ordinal);
        Assert.Contains("families.brute.traits.works.needs.tier.level: 2\n", dump, StringComparison.Ordinal);
    }

    [Fact]
    public void The_bake_keeps_what_each_level_writes_inside_a_block()
    {
        var baked = BakeTests.Baked(Loaded);
        var needs = Works(baked, "grunt").Needs!.Value; // !: written

        Assert.Equal(Loaded.Dump(), baked.Dump());
        Assert.Equal(10, needs.Points);
        Assert.Equal([("wood", 5L), ("stone", 2L)], needs.Goods!.Items.ToArray()); // !: written
        Assert.Equal((2L, 3L), (needs.Tier!.Value.Level, needs.Tier.Value.Bonus)); // !: written
    }

    [Fact]
    public void A_block_in_a_trait_given_whole_to_the_builder_writes_every_field_it_holds()
    {
        var builder = new GameDataBuilder(LoumGame.Definition);
        builder.Settings(new SimSettings { TicksPerSecond = 20 });
        var families = builder.Section<FamilyEntry>(["brute"]);
        var works = new WorkData
        {
            Needs = new NeedsBlock
            {
                Points = 10,
                Tier = new TierBlock { Level = 2 },
            },
        };
        builder.Entry(families[0], new FamilyEntry { Traits = builder.Traits([builder.Trait(works)]) });

        var data = builder.Build();

        Assert.True(data.Entry(data.Find<FamilyEntry>("brute")).Traits.TryGet<WorkData>(out var built));
        Assert.Equal((10L, 2L), (built.Needs!.Value.Points, built.Needs.Value.Tier!.Value.Level)); // !: given
        Assert.Contains("families.brute.traits.works.needs.points: 10\n", data.Dump(), StringComparison.Ordinal);
        Assert.Contains("families.brute.traits.works.needs.tier.level: 2\n", data.Dump(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_builder_refuses_a_line_whose_block_leaves_out_a_required_field()
    {
        var builder = new GameDataBuilder(LoumGame.Definition);
        // A4: the block given as the bake's generated code gives it, its bonus alone written: what this test is about.
        var tier = BlockShape.With(new TierBlock { Bonus = 1 }, 0b10UL);

        Assert.Equal(
            "`drills.tier` needs `level`. (Parameter 'lines')",
            Assert
                .Throws<ArgumentException>(() => builder.Lines([(new DrillData { Reps = 1, Tier = tier }, 0b11UL)]))
                .Message
        );
    }

    [Fact]
    public void The_builder_takes_a_line_whose_block_is_built_by_hand_whole()
    {
        var builder = new GameDataBuilder(LoumGame.Definition);
        var line = new DrillData
        {
            Reps = 1,
            Tier = new TierBlock { Level = 2 },
        }; // its level set, no bits given

        // Before, refused: "`drills.tier` needs `level`".
        Assert.Null(Record.Exception(() => builder.Lines([(line, 0b11UL)])));
    }

    [Fact]
    public void A_trait_tree_shows_a_block_in_a_line_on_one_line()
    {
        var data = TestSims.Load(WithDrills("[ { reps: 3, tier: { level: 4 } } ]"));

        var lines = data.TraitTree("units", "grunt")!.AsValueEnumerable().Select(static l => l.Text).ToArray(); // !: grunt is there
        Assert.Contains("drills: { reps: 3, tier: { level: 4 } }", lines);
    }
}
