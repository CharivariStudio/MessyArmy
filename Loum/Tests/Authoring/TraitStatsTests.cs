using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Core;

namespace Loum.Tests.Authoring;

/// <summary>
/// A named trait's own stat (decisions 277, 283, 284, 296 and 297): written under its `stat:`,
/// named by the trait; a level that has the trait tunes it by the trait's name, field by field; a
/// tune of a trait the level doesn't have is left out with a warning (decision 281); its bounds
/// checked on what each entry holds.
/// </summary>
public sealed class TraitStatsTests
{
    // calm is a stat of its own; plain carries none. The grunt includes calm and tunes it; the
    // shaman tunes nothing; the faction's tune and include are each test's.
    private const string Base = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: {} }
        factions:
          types:
            orc: { is: brute, traits: { ORC } }
        units:
          types:
            grunt: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { decay: { amount: 1, every: 2s } } } } } }
            shaman: { is: orc, traits: { SHAMAN } }
        traits:
          types:
            calm: { stats: { value: { start: 60, max: 100 } } }
            plain: {}
        """;

    private static string Text(string orc = "", string shaman = "") =>
        Base.Replace("ORC", orc, StringComparison.Ordinal).Replace("SHAMAN", shaman, StringComparison.Ordinal);

    private static DataLoad Load(string text) =>
        GameData.Load([("data.yaml", text)], LoumGame.Definition, Path.Combine(Path.GetTempPath(), "loum-no-assets"));

    private static string[] Messages(DataLoad load, Severity severity) =>
        [.. load.Diagnostics.AsValueEnumerable().Where(d => d.Severity == severity).Select(static d => d.Message)];

    // A load's data, asserted there: what a warning still loads.
    private static GameData Loaded(DataLoad load)
    {
        Assert.NotNull(load.Data);
        return load.Data;
    }

    private static StatData? Calm(GameData data, string unit)
    {
        foreach (var (key, stat) in data.Entry(data.Find<UnitEntry>(unit)).Traits.Keyed<StatData>())
        {
            if (data.Key(key) == "calm.value")
                return stat;
        }
        return null;
    }

    [Fact]
    public void A_tune_writes_over_the_traits_stat_field_by_field()
    {
        var data = TestSims.Load(Text());

        var calm = Calm(data, "grunt")!.Value; // !: the grunt includes calm
        Assert.Equal((6_000L, 10_000L), (calm.Start, calm.Max)); // the trait's
        Assert.Equal(new Loum.Values.Rate(100, 40), calm.Decay); // the grunt's
        Assert.Null(Calm(data, "shaman")); // includes nothing
    }

    [Theory]
    [InlineData("include: [ calm ]", "")] // a level above includes it
    [InlineData("", "include: [ calm ]")] // the level itself
    public void A_tune_binds_where_the_level_or_one_above_has_the_trait(string orc, string shamanInclude)
    {
        var load = Load(
            Text(
                orc,
                shamanInclude + (shamanInclude.Length > 0 ? ", " : "") + "calm: { stats: { value: { start: 30 } } }"
            )
        );

        Assert.Empty(Messages(load, Severity.Warning));
        Assert.Equal(3_000, Calm(Loaded(load), "shaman")?.Start);
    }

    [Fact]
    public void A_tune_of_a_trait_the_level_doesnt_have_is_left_out_with_a_warning()
    {
        // The faction tunes calm without including it: its units below would get a stat nobody
        // gave them; the grunt includes calm itself, below the faction, so it has it anyway.
        var load = Load(Text(orc: "calm: { stats: { value: { start: 10 } } }"));

        Assert.Equal(
            [
                "`calm` isn't included here, nor above: this tune of `calm.value` doesn't bind (decision 283) and is left out (decision 281). Include `calm` here, or tune it where it's included.",
            ],
            Messages(load, Severity.Warning)
        );
        var data = Loaded(load); // a warning loads
        Assert.Null(Calm(data, "shaman"));
        Assert.Equal(6_000, Calm(data, "grunt")?.Start); // the trait's, the faction's tune gone
    }

    [Fact]
    public void A_sections_blocks_tune_binds_when_the_block_includes_the_trait_or_every_holder_has_it_above()
    {
        var included = Load(
            Text()
                .Replace(
                    "units:\n",
                    "units:\n  traits: { include: [ calm ], calm: { stats: { value: { start: 20 } } } }\n",
                    StringComparison.Ordinal
                )
        );
        var above = Load(
            Text(orc: "include: [ calm ]")
                .Replace(
                    "units:\n",
                    "units:\n  traits: { calm: { stats: { value: { start: 20 } } } }\n",
                    StringComparison.Ordinal
                )
        );
        var missing = Load(
            Text()
                .Replace(
                    "units:\n",
                    "units:\n  traits: { calm: { stats: { value: { start: 20 } } } }\n",
                    StringComparison.Ordinal
                )
        );

        Assert.Empty(Messages(included, Severity.Warning));
        Assert.Equal(2_000, Calm(Loaded(included), "shaman")?.Start);
        Assert.Empty(Messages(above, Severity.Warning));
        Assert.Equal(2_000, Calm(Loaded(above), "shaman")?.Start);
        Assert.Single(Messages(missing, Severity.Warning)); // the shaman has no calm above the block
        Assert.Null(Calm(Loaded(missing), "shaman"));
    }

    // Decision 298: soothing includes calm and tunes it, so beside calm in one include list it wins.
    private const string Soothing =
        "\n    soothing: { include: [ calm ], calm: { stats: { value: { start: 90 } } } }\n    bundle: { include: [ calm ] }\n    deep: { include: [ bundle, soothing ] }\n";

    [Theory]
    [InlineData("include: [ calm, soothing ]")]
    [InlineData("include: [ soothing, calm ]")]
    [InlineData("include: [ bundle, soothing ]")] // calm carried in a bundle: soothing still tunes it
    [InlineData("include: [ deep ]")] // a deeper tune, through a bundle beside it
    public void A_trait_that_includes_another_wins_over_it_in_one_include_list(string include)
    {
        var load = Load(Text(shaman: include) + Soothing);

        Assert.Empty(Messages(load, Severity.Error));
        Assert.Equal(9_000, Calm(Loaded(load), "shaman")?.Start);
    }

    [Fact]
    public void Two_traits_each_tuning_what_the_other_brings_collide()
    {
        // twist tunes calm and carries grit; turn tunes grit and carries calm: no order settles both.
        var text =
            Text(shaman: "include: [ twist, turn ]")
            + "\n    grit: { stats: { value: { start: 1 } } }"
            + "\n    twist: { include: [ calm, grit ], calm: { stats: { value: { start: 5 } } } }"
            + "\n    turn: { include: [ calm, grit ], grit: { stats: { value: { start: 7 } } } }\n";

        Assert.Equal(
            [
                "`twist` and `turn` both write `grit.stats.value.start`: write it in the entry itself, which wins over its includes.",
            ],
            Messages(Load(text), Severity.Error)
        ); // a loop merges as written: twist wins calm, turn can't win grit
    }

    [Fact]
    public void An_include_waited_for_is_placed_just_before_what_waits_others_staying_as_written()
    {
        var data = TestSims.Load(
            Text(shaman: "include: [ bundle, grit, soothing ]")
                + Soothing
                + "    grit: { stats: { value: { start: 1 } } }\n"
        );

        var included = data.TraitTree(data.Find<UnitEntry>("shaman"))
            .AsValueEnumerable()
            .Where(static l => l.Source == "included")
            .Select(static l => l.Text)
            .ToArray();

        Assert.Equal(["soothing", "bundle", "grit"], included);
        Assert.Equal(9_000, Calm(data, "shaman")?.Start);
    }

    [Fact]
    public void A_loop_through_three_includes_merges_as_written()
    {
        // left wins calm over mid, mid grit over right, right joy over left: a loop, kept as written.
        var text =
            Text(shaman: "include: [ left, mid, right ]")
            + "\n    grit: { stats: { value: { start: 1 } } }"
            + "\n    joy: { stats: { value: { start: 1 } } }"
            + "\n    left: { include: [ calm, joy ], calm: { stats: { value: { start: 5 } } } }"
            + "\n    mid: { include: [ calm, grit ], grit: { stats: { value: { start: 7 } } } }"
            + "\n    right: { include: [ grit, joy ], joy: { stats: { value: { start: 9 } } } }\n";

        Assert.Equal(
            [
                "`left` and `right` both write `joy.stats.value.start`: write it in the entry itself, which wins over its includes.",
            ],
            Messages(Load(text), Severity.Error)
        );
    }

    [Fact]
    public void Each_fields_winner_orders_the_includes_across_fields()
    {
        // carrier brings calm; sharpen tunes grit; soothe tunes calm and brings grit. soothe
        // waits for sharpen (grit), carrier for soothe (calm): sharpen, soothe, carrier.
        var load = Load(
            Text(shaman: "include: [ carrier, sharpen, soothe ]")
                + "\n    grit: { stats: { value: { start: 1 } } }"
                + "\n    carrier: { include: [ calm ] }"
                + "\n    sharpen: { include: [ grit ], grit: { stats: { value: { start: 9 } } } }"
                + "\n    soothe: { include: [ calm, grit ], calm: { stats: { value: { start: 90 } } } }\n"
        );

        Assert.Empty(Messages(load, Severity.Error));
        Assert.Equal(9_000, Calm(Loaded(load), "shaman")?.Start);
    }

    [Fact]
    public void Two_traits_tuning_one_neither_including_the_other_still_collide() =>
        Assert.Contains(
            "`soothing` and `angry` both write `calm.stats.value.start`: write it in the entry itself, which wins over its includes.",
            Messages(
                Load(
                    Text(shaman: "include: [ soothing, angry ]")
                        + Soothing
                        + "    angry: { include: [ calm ], calm: { stats: { value: { start: 10 } } } }\n"
                ),
                Severity.Error
            )
        );

    [Fact]
    public void The_trait_tree_lists_the_more_specific_include_first_its_field_not_replaced()
    {
        var data = TestSims.Load(Text(shaman: "include: [ calm, soothing ]") + Soothing);

        var included = data.TraitTree(data.Find<UnitEntry>("shaman"))
            .AsValueEnumerable()
            .Where(static l => l.Source == "included")
            .ToArray();

        Assert.Equal(["soothing", "calm"], included.AsValueEnumerable().Select(static l => l.Text).ToArray());
        Assert.Contains(new TraitLine("calm.stats.value.start: 90", "soothing", [], false), included[0].Children);
        Assert.Contains(new TraitLine("calm.stats.value.start: 60", "calm", [], true), included[1].Children);
    }

    [Theory]
    [InlineData("    soothing: { calm: { stats: { value: { start: 5 } } } }\n", 1)] // a named trait tuning one it doesn't include
    [InlineData("    soothing: { include: [ calm ], calm: { stats: { value: { start: 5 } } } }\n", 0)]
    public void A_named_traits_tune_binds_through_its_own_includes(string trait, int warnings) =>
        Assert.Equal(warnings, Messages(Load(Text() + "\n" + trait), Severity.Warning).Length);

    [Theory]
    [InlineData(
        "include: [ calm ], calm: { stats: { value: { start: 1, zones: {} } } }",
        "`zones` is `calm.value`'s, written where `calm` declares it: a tune writes its other fields (decisions 278 and 304)."
    )]
    [InlineData(
        "include: [ calm ], calm: { stats: { value: { start: 1, margin: 2 } } }",
        "`margin` is `calm.value`'s, written where `calm` declares it: a tune writes its other fields (decisions 278 and 304)."
    )]
    [InlineData(
        "include: [ calm ], calm: 3",
        "`calm` tunes the named trait: `calm: { stats: { value: { decay: ... } } }`."
    )]
    [InlineData(
        "stat: { start: 1 }",
        "`stat:` went (decision 304): a named trait names each of its stats under `stats:`, `stats: { value: { start: 100 } }`, and a level tunes one the same way."
    )]
    [InlineData(
        "include: [ calm ], calm: { stat: { start: 1 } }",
        "`stat:` went (decision 304): a named trait names each of its stats under `stats:`, `stats: { value: { start: 100 } }`, and a level tunes one the same way."
    )]
    [InlineData(
        "include: [ calm ], calm: { stats: { Value: { start: 1 } } }",
        "`Value` isn't snake_case: write `value` (lowercase letters, digits and single `_`, starting with a letter)."
    )]
    [InlineData(
        "include: [ calm ], calm: { stats: [ value ] }",
        "`stats` is a map of stats, each by its name: `stats: { value: { start: 100 } }`."
    )]
    [InlineData(
        "include: [ calm ], calm: { stats: { value: { start: 120 } } }",
        "`calm.value` starts at 120, outside its bounds, 0 to 100."
    )]
    [InlineData(
        "include: [ calm ], calm: { stats: { value: { min: 150 } } }",
        "`calm.value` runs from 150 to 100: its `min` is above its `max`."
    )]
    public void A_tune_the_data_cant_mean_is_an_error_at_its_line(string traits, string error) =>
        Assert.Contains(error, Messages(Load(Text(shaman: traits)), Severity.Error));

    [Fact]
    public void A_tune_of_a_stat_its_trait_doesnt_declare_is_left_out_with_a_warning()
    {
        // Decision 306: it names nothing; the key it wrote gets no handle.
        var load = Load(Text(shaman: "include: [ plain ], plain: { stats: { value: { start: 1 } } }"));

        Assert.Equal(
            [
                "`plain.value` has no stat to tune: `traits.plain` declares none, under `stats:` (decision 304). This tune is left out (decision 281).",
            ],
            Messages(load, Severity.Warning)
        );
        var data = Loaded(load);
        Assert.DoesNotContain(
            "new(\"plain\", \"value\")",
            ContentCode.Write(data, "Game.Baked", "test"),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_start_no_level_writes_is_one_error_not_a_start_outside_the_bounds() =>
        Assert.Equal(
            ["`units.grunt`'s `calm.stats.value` needs `start`: no level of its chain writes it (decision 292)."],
            Messages(
                Load(
                    Text()
                        .Replace(
                            "calm: { stats: { value: { start: 60, max: 100 } } }",
                            "calm: { stats: { value: { min: 10, max: 100 } } }",
                            StringComparison.Ordinal
                        )
                ),
                Severity.Error
            )
        );

    [Fact]
    public void A_named_traits_own_mistake_is_said_once_at_it_though_a_holder_tunes_it() =>
        Assert.Equal(
            ["`calm.value` runs from 80 to 10: its `min` is above its `max`."],
            Messages(
                Load(
                    Text()
                        .Replace(
                            "calm: { stats: { value: { start: 60, max: 100 } } }",
                            "calm: { stats: { value: { start: 50, min: 80, max: 10 } } }",
                            StringComparison.Ordinal
                        )
                ),
                Severity.Error
            )
        );

    [Fact]
    public void A_named_traits_own_stat_is_checked_though_nothing_includes_it() =>
        Assert.Contains(
            "`lonely.value` runs from 50 to 10: its `min` is above its `max`.",
            Messages(
                Load(Text() + "\n    lonely: { stats: { value: { start: 5, min: 50, max: 10 } } }\n"),
                Severity.Error
            )
        );

    [Fact]
    public void A_named_traits_tune_of_another_is_checked_where_its_held_not_alone() =>
        // Alone, soothing's `max: -5` would cross the 0 a stat's min is unless written; held,
        // it meets calm's own min, -10, and its start, -8.
        Assert.Empty(
            Messages(
                Load(
                    Text(shaman: "include: [ soothing ]")
                        .Replace(
                            "calm: { stats: { value: { start: 60, max: 100 } } }",
                            "calm: { stats: { value: { start: -8, min: -10, max: 100 } } }",
                            StringComparison.Ordinal
                        ) + "\n    soothing: { include: [ calm ], calm: { stats: { value: { max: -5 } } } }\n"
                ),
                Severity.Error
            )
        );

    [Theory]
    [InlineData("min: 10")]
    [InlineData("max: 90")]
    public void A_tune_of_a_trait_with_zones_writes_no_bound(string bound) =>
        Assert.Contains(
            "`calm.value`'s zones are set on its bounds: a tune writes no `min` or `max` (decision 286).",
            Messages(
                Load(
                    Text(shaman: $"include: [ calm ], calm: {{ stats: {{ value: {{ {bound} }} }} }}")
                        .Replace("max: 100 }", "max: 100, zones: { low: { from: 0 } } }", StringComparison.Ordinal)
                ),
                Severity.Error
            )
        );

    [Fact]
    public void A_level_whose_only_tune_doesnt_bind_holds_no_stat()
    {
        var data = Loaded(Load(Text(orc: "calm: { stats: { value: { start: 10 } } }")));

        Assert.False(data.Entry(data.Find<FactionEntry>("orc")).Traits.Has<StatData>());
        Assert.DoesNotContain("factions.orc.traits.stats", data.Dump(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("margin")]
    [InlineData("zones")]
    public void A_stats_margin_and_zones_are_a_named_traits_own(string key) =>
        Assert.Contains(
            $"`{key}` is a stat's (decision 304): write it in the stat it splits, `stats: {{ value: {{ margin: 2, zones: {{ ... }} }} }}`.",
            Messages(Load(Text(shaman: $"{key}: 2")), Severity.Error)
        );

    // A section's field naming a stat (TemplateEntry.Watched): read as a modifier's stat is, its value only.
    private static DataLoad Watched(string stat) =>
        Load(Text() + $"\ntemplates:\n  types:\n    a: {{ watched: {stat} }}\n");

    [Fact]
    public void A_stat_field_names_a_traits_stat()
    {
        var data = Loaded(Watched("calm.value"));

        Assert.Equal("calm.value", data.Entry(data.Find<TemplateEntry>("a")).Watched?.ToString());
        Assert.Contains("templates.a.watched: calm.value\n", data.Dump(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "calm.value.decay",
        "`watched` reads a stat's value: write its trait and its name, as `hunger.value`, with no `.decay`, `.min` or `.max`."
    )]
    [InlineData("\"calm.value\"", "`watched` is a stat, by its trait and its name: `hunger.value`.")]
    [InlineData(
        "mobile.speed",
        "`mobile` is a trait declared in C#, and declares no stat: a stat is a named trait's, `trait.stat` (decisions 301 and 304)."
    )]
    public void A_stat_field_the_data_cant_mean_is_an_error(string stat, string error) =>
        Assert.Contains(error, Messages(Watched(stat), Severity.Error));

    [Theory]
    [InlineData("calm.vaule", "`calm.vaule` isn't a stat: did you mean `calm.value`?")]
    [InlineData("calm", "`calm` isn't a stat: a stat is named with its trait (decision 304): `calm.value`.")]
    [InlineData(
        "calm.decay",
        "`calm.decay` isn't a stat: a stat's part comes after its name (decision 304), `calm.value.decay`."
    )]
    public void A_stat_field_naming_no_stat_its_trait_declares_is_left_unset_with_a_warning(string stat, string why)
    {
        var load = Watched(stat);

        Assert.Equal([why + " This field is left out (decision 281)."], Messages(load, Severity.Warning));
        var data = Loaded(load);
        Assert.Null(data.Entry(data.Find<TemplateEntry>("a")).Watched); // decision 306: left unset
    }

    [Fact]
    public void A_stat_field_on_a_traits_stat_is_new_and_left_unset()
    {
        var load = Watched("combatant.attack");

        var data = Loaded(load);
        Assert.Contains(
            load.Diagnostics,
            static d => d.Severity == Severity.New && d.Message == "`combatant.attack` isn't implemented yet"
        );
        Assert.Null(data.Entry(data.Find<TemplateEntry>("a")).Watched);
    }

    [Fact]
    public void A_trait_tuning_itself_is_an_error() =>
        Assert.Contains(
            "`calm` is this trait: write its `stats:` directly, not under its own name.",
            Messages(
                Load(
                    Text()
                        .Replace(
                            "calm: { stats: { value: { start: 60, max: 100 } } }",
                            "calm: { stats: { value: { start: 60 } }, calm: { stats: { value: { max: 100 } } } }",
                            StringComparison.Ordinal
                        )
                ),
                Severity.Error
            )
        );

    [Theory]
    [InlineData(
        "mobile",
        "`mobile` is a trait declared in C#: a level tunes a named trait by its name (decision 283), so a named trait isn't named like one; name it otherwise."
    )]
    [InlineData(
        "include",
        "`include` is a key of its own in a block of traits or a named trait: name the named trait otherwise (a level tunes a named trait by its name, decision 283)."
    )]
    [InlineData(
        "on_fire",
        "`on_fire` reads as a hook in a block of traits, `on_<event>` (decision 342): a level tunes a named trait by its name (decision 283), so name it otherwise."
    )]
    public void A_named_trait_isnt_named_like_a_trait_or_a_reserved_key(string name, string error) =>
        Assert.Contains(error, Messages(Load(Text() + $"\n    {name}: {{}}\n"), Severity.Error));

    [Fact]
    public void An_entrys_own_stats_are_new_until_their_first_user()
    {
        var load = Load(Text(shaman: "stats: { mana: { start: 1 } }"));

        var data = Loaded(load); // decision 296: planned, not wrong
        Assert.Contains(
            load.Diagnostics,
            static d =>
                d.Severity == Severity.New
                && d.Message
                    == "`stats` isn't implemented yet here: a named trait declares stats (decision 304), and a level tunes one by the trait's name, `hunger: { stats: { value: { ... } } }`"
        );
        Assert.Null(Calm(data, "shaman"));
    }

    [Fact]
    public void A_key_close_to_a_named_trait_gets_a_hint() =>
        Assert.Contains(
            Load(Text(shaman: "clam: { stats: { value: { start: 1 } } }")).Diagnostics,
            static d => d.Severity == Severity.New && d.Message == "`clam` isn't implemented yet: did you mean `calm`?"
        );

    [Fact]
    public void A_tunes_other_keys_are_new()
    {
        var load = Load(Text(shaman: "include: [ calm ], calm: { mobile: { speed: 1 } }"));

        Loaded(load);
        Assert.Contains(
            load.Diagnostics,
            static d =>
                d.Severity == Severity.New
                && d.Message.StartsWith("`calm.mobile` isn't implemented yet", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void A_stat_with_a_negative_minimum_starts_its_zones_there_and_its_sim_bounds_hold()
    {
        var data = TestSims.Load(
            Text()
                .Replace(
                    "calm: { stats: { value: { start: 60, max: 100 } } }",
                    "calm: { stats: { value: { start: 0, min: -10.5, max: 100, zones: { low: { from: -10.5 }, high: { from: 0 } } } } }",
                    StringComparison.Ordinal
                )
                .Replace(
                    "calm: { stats: { value: { decay: { amount: 1, every: 2s } } } }",
                    "calm: { stats: { value: { decay: { amount: 50, every: 1s } } } }",
                    StringComparison.Ordinal
                )
        );
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 1));

        for (var tick = 0; tick < 40; tick++)
            sim.Step(); // 50 a second for 2 s: down to the minimum, never past it

        using var units = sim.World.Query().With<SimId>(Access.Read).Build();
        var grunts = new List<Entity>();
        foreach (var chunk in units)
            grunts.AddRange(chunk.Entities.ToArray());
        var grunt = Assert.Single(grunts);
        var calm = sim.World.GetStat(grunt, sim.Content.KeyOf(Key(data)));
        Assert.Equal((-1_050, -1_050), (calm.Value, calm.Min));
        Assert.Equal(
            0,
            sim.World.Get<GaugeZone>(grunt, sim.Content.GaugeOf(data.Stat(new StatKey("calm", "value")))).Index
        );
    }

    private static TraitKey<StatData> Key(GameData data)
    {
        foreach (var (key, _) in data.Entry(data.Find<UnitEntry>("grunt")).Traits.Keyed<StatData>())
            return key;
        throw new InvalidOperationException("The grunt has no stat.");
    }

    [Fact]
    public void A_stat_with_no_max_has_no_top()
    {
        // Decision 284: `max` unless written is as far as a stat holds, not a need's 100.
        var data = TestSims.Load(
            Text()
                .Replace(
                    "calm: { stats: { value: { start: 60, max: 100 } } }",
                    "calm: { stats: { value: { start: 150 } } }",
                    StringComparison.Ordinal
                )
        );
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 1));
        sim.Step();

        using var units = sim.World.Query().With<SimId>(Access.Read).Build();
        var grunts = new List<Entity>();
        foreach (var chunk in units)
            grunts.AddRange(chunk.Entities.ToArray());
        Assert.Equal(15_000 - 3, sim.World.GetStat(Assert.Single(grunts), sim.Content.KeyOf(Key(data))).Base); // a tick's decay, 1 every 2 s
    }

    [Fact]
    public void A_bool_field_is_read_as_true_or_false()
    {
        var free = TestSims.Load(Text().Replace("max: 100 }", "max: 100, fixed: false }", StringComparison.Ordinal));
        var wrong = Load(Text().Replace("max: 100 }", "max: 100, fixed: 1 }", StringComparison.Ordinal));

        Assert.False(Calm(free, "grunt")?.Fixed);
        Assert.Contains(
            "traits.calm.traits.stats.\"calm.value\".fixed: false\n",
            free.Dump(),
            StringComparison.Ordinal
        );
        Assert.Contains(Messages(wrong, Severity.Error), static m => m.Contains("`fixed`", StringComparison.Ordinal));
    }
}
