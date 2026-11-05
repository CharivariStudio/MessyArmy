using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// Gauges (decisions 158 to 163 and 174): written under their stat's word and key, read and
/// checked at load, each unit's zone kept by Loum's threshold pass after the decay, with a margin, its
/// first zone entered on its first tick, each change a <see cref="ZoneChanged"/> event.
/// </summary>
public sealed class GaugesTests
{
    // 20 ticks a second. calm starts at 70 % and loses 1 % a second, 100 basis points per 20 ticks;
    // grit, with no gauge in most tests, stays.
    private const string Units = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: {} }
        factions:
          types:
            orc: { is: brute, traits: {} }
        units:
          types:
            sage: { is: orc, traits: { moods: { calm: { start: 70, decay: { amount: 1, every: 1s } }, grit: { start: 20 } } } }
            rock: { is: orc, traits: {} }
        """;

    private const string Gauges = """

        gauges:
          moods:
            calm: { margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } }
        """;

    private static readonly GameData Loaded = TestSims.Load(Units + Gauges);

    private static (GameData? Data, string[] Errors) Load(params (string File, string Text)[] files)
    {
        var load = GameData.Load(files, LoumGame.Definition, Path.Combine(Path.GetTempPath(), "loum-no-assets"));
        return (
            load.Data,
            load.Diagnostics.AsValueEnumerable()
                .Where(static d => d.Severity == Severity.Error)
                .Select(static d => d.Message)
                .ToArray()
        );
    }

    private static string[] Errors(string gauges) => Load(("data.yaml", Units + "\ngauges:\n" + gauges)).Errors;

    private static Sim Sages(int count) => new(1, Loaded, SimStart.Empty.Spawn(Loaded.Find<UnitEntry>("sage"), count));

    // A system reading every zone change, as a game's or a presenter's would.
    private sealed class Watcher(SystemSetup setup) : ISystem
    {
        private readonly EventReader<ZoneChanged> _changes = setup.Events<ZoneChanged>();

        public List<(long Tick, ZoneChanged Change)> Seen { get; } = [];

        public void Run(in Tick tick)
        {
            foreach (var change in _changes.Read())
                Seen.Add((tick.Number, change));
        }
    }

    private static (Sim Sim, Watcher Watcher) Watched(int sages)
    {
        var sim = Sages(sages);
        Watcher? watcher = null;
        sim.Add(setup => watcher = new Watcher(setup));
        return (sim, watcher!); // !: Add ran the factory
    }

    [Fact]
    public void A_gauge_is_its_paths_stat_and_reads_its_margin_and_its_zones()
    {
        var gauge = Loaded.Entry(Loaded.Find<GaugeEntry>("moods.calm"));

        Assert.Equal("moods.calm", gauge.Stat.ToString());
        Assert.Equal(200, gauge.Margin); // 2 %, in basis points
        Assert.Equal([("raging", 0L), ("tense", 4_000L), ("serene", 6_000L)], gauge.Zones.Items.ToArray());
    }

    [Fact]
    public void A_gauges_handle_is_its_path()
    {
        var calm = new EntryKey<GaugeEntry>("moods.calm");

        Assert.Same(Loaded.Find<GaugeEntry>("moods.calm"), Loaded.Id(calm));
        Assert.Equal("gauges.moods.calm", calm.ToString());
    }

    [Theory]
    [InlineData("calm")]
    [InlineData("moods.calm.decay")]
    [InlineData("moods.Calm")]
    public void A_gauges_handle_names_a_word_and_a_key(string key)
    {
        var error = Assert.Throws<ArgumentException>(() => new EntryKey<GaugeEntry>(key));

        Assert.StartsWith(
            $"`{key}` isn't a grouped entry's key: write the word's key and the entry's, `needs.hunger`",
            error.Message
        );
    }

    [Fact]
    public void Another_sections_handle_has_no_dot()
    {
        var error = Assert.Throws<ArgumentException>(() => new EntryKey<UnitEntry>("orc.sage"));

        Assert.StartsWith("`orc.sage` isn't snake_case", error.Message);
    }

    [Theory]
    [InlineData("  moods:\n    clam: { zones: { a: { from: 0 } } }", "`moods.clam` isn't a mood: did you mean `calm`?")]
    [InlineData(
        "  vitals:\n    stamina: { zones: { a: { from: 0 } } }",
        "`vitals`'s keys aren't stats: `vitals.stamina` names no stat."
    )]
    [InlineData(
        "  moods:\n    calm: { stat: moods.calm, zones: { a: { from: 0 } } }",
        "A gauge's stat is its path (decision 174): `moods.calm` already names it; remove `stat`."
    )]
    [InlineData(
        "  moods: [ calm ]",
        "`gauges.moods` is a map of entries keyed by `moods`'s keys: `moods: { hunger: {...} }`."
    )]
    [InlineData("  moods:\n    calm: { zones: { Low: { from: 0 } } }", "`Low` isn't snake_case")]
    [InlineData("  moods:\n    calm: { zones: { a: { from: 101 } } }", "`a` is 101: it's between 0 and 100.")]
    [InlineData("  moods:\n    calm: [ a ]", "`moods.calm` is a map of fields (`name:`, `is:`...).")]
    [InlineData(
        "  moods:\n    moods: { zones: { a: { from: 0 } } }",
        "`gauges.moods.moods` can't have a handle: it would be named `Gauges.Moods.Moods`, its own class's name. Rename the entry."
    )]
    [InlineData(
        "  gauges:\n    calm: { zones: { a: { from: 0 } } }",
        "`gauges.gauges.calm` can't have a handle: it would be named `Gauges.Gauges`, its own class's name. Rename the entry."
    )]
    [InlineData(
        "  moods:\n    equals: { zones: { a: { from: 0 } } }",
        "`gauges.moods.equals` can't have a handle: it would be named `Gauges.Moods.Equals`, the name of `object.Equals`, which every class has. Rename the entry."
    )]
    public void A_gauge_the_data_cant_mean_is_an_error_at_its_line(string gauges, string error) =>
        Assert.Contains(Errors(gauges), e => e.StartsWith(error, StringComparison.Ordinal));

    [Theory]
    [InlineData(
        "  Moods:\n    calm: { zones: { a: { from: 0 } } }",
        "`Moods` isn't snake_case: write `moods` (lowercase letters, digits and single `_`, starting with a letter)."
    )]
    [InlineData(
        "  moods:\n    Calm: { zones: { a: { from: 0 } } }",
        "`Calm` isn't snake_case: write `calm` (lowercase letters, digits and single `_`, starting with a letter)."
    )]
    public void A_gauge_keyed_not_in_snake_case_is_one_error_its_stat_read_as_the_fix(string gauges, string error) =>
        Assert.Equal([error], Errors(gauges));

    [Fact]
    public void A_section_of_gauges_not_written_as_words_is_an_error() =>
        Assert.Contains(
            "`gauges` is a map of words, each a map of entries keyed by its keys: `gauges: { needs: { hunger: {...} } }`.",
            Load(("data.yaml", Units + "\ngauges: [ calm ]\n")).Errors
        );

    [Fact]
    public void A_gauge_written_in_two_files_is_an_error_at_the_second()
    {
        var (data, errors) = Load(
            ("a.yaml", Units + Gauges),
            ("b.yaml", "gauges:\n  moods:\n    calm: { zones: { calm_low: { from: 0 } } }\n")
        );

        Assert.Null(data);
        Assert.Equal(
            ["`moods.calm` is already in `gauges` at a.yaml:14: an id is unique in its section across all files."],
            errors
        );
    }

    [Fact]
    public void Two_files_may_write_gauges_of_one_word()
    {
        var (data, errors) = Load(
            ("a.yaml", Units + Gauges),
            ("b.yaml", "gauges:\n  moods:\n    grit: { zones: { soft: { from: 0 } } }\n")
        );

        Assert.Empty(errors);
        Assert.Equal(
            ["moods.calm", "moods.grit"],
            data!.Ids<GaugeEntry>().AsValueEnumerable().Select(id => data.Key(id)).ToArray() // !: no errors
        );
    }

    [Fact]
    public void A_word_with_no_gauges_under_it_adds_none() =>
        Assert.Empty(TestSims.Load(Units + "\ngauges:\n  moods:\n").Ids<GaugeEntry>().ToArray());

    [Theory]
    [InlineData("    calm: { zones: {} }", "A gauge needs at least one zone.")]
    [InlineData(
        "    calm: { zones: { a: { from: 10 }, b: { from: 20 } } }",
        "The first zone, `a`, starts at the stat's minimum: 0, not 10 %."
    )]
    [InlineData(
        "    calm: { zones: { a: { from: 0 }, b: { from: 30 }, c: { from: 30 } } }",
        "`c` starts at 30 %, not above `b`: each zone starts above the one before."
    )]
    [InlineData(
        "    calm: { zones: { a: { from: 0 } } }\n    grit: { zones: { a: { from: 0 } } }",
        "`a` is already in `traits` at data.yaml:14: a zone is a trait (decision 180), so zone names and trait ids are unique together."
    )]
    [InlineData(
        "    calm: { margin: 20, zones: { a: { from: 0 }, b: { from: 20 }, c: { from: 60 } } }",
        "A margin of 20 % is as wide as `a`, 20 %: a unit that left it would never come back down; make the margin narrower than every zone."
    )]
    [InlineData(
        "    calm: { margin: 12.5, zones: { a: { from: 0 }, b: { from: 50 }, c: { from: 60 } } }",
        "A margin of 12.5 % is as wide as `b`, 10 %: a unit that left it would never come back down; make the margin narrower than every zone."
    )]
    public void The_headers_rules_for_zones_are_checked(string gauges, string error) =>
        Assert.Equal([error], Errors("  moods:\n" + gauges));

    [Fact]
    public void A_gauges_prefab_is_named_after_its_path()
    {
        // One flat name (decision 44), given to Flecs in builds with names (LOUM_NAMES).
        Assert.Equal("gauges::moods::calm", SimContent.Name("gauges", "moods.calm"));
        Assert.Equal("units::sage", SimContent.Name("units", "sage"));
        Assert.Equal("", SimContent.Name("gauges", "moods.this")); // `this` is a Flecs token: no name
    }

    [Theory]
    [InlineData(
        "    calm: { zones: { a: 0 } }",
        "A zone is a map, its bound and its trait (decision 180): `a: { from: 20, look: { name: ... } }`."
    )]
    [InlineData(
        "    calm: { zones: { a: {} } }",
        "`gauges.moods.calm.zones.a` needs `from`: where the zone starts, in %."
    )]
    [InlineData(
        "    calm: { zones: { a: { from: 0 } }, while: [] }",
        "A gauge has no `while` (decisions 176 and 180): write a zone's effects in the zone, beside its `from`, as a trait's words."
    )]
    [InlineData(
        "    calm: { zones: { a: { from: 0, mobile: { speed: 3 } } } }",
        "`a` holds `mobile`, which a unit can't gain or lose in play yet (decision 154): a zone's trait holds `modifiers` for now."
    )]
    [InlineData(
        "    calm: { zones: { look_schema: { from: 0 } } }",
        "`gauges.moods.calm.zones.look_schema`: a zone is a trait, and `look_schema` names what a section's entries show, never a trait (decision 97); name the zone otherwise."
    )]
    [InlineData(
        "    calm: { zones: { a: { from: 0, is: rock } } }",
        "A named trait is written flat (decision 167): put its words directly under `gauges.moods.calm.zones.a`, without `is`."
    )]
    public void A_zone_the_data_cant_mean_is_an_error_at_its_line(string gauges, string error) =>
        Assert.Contains(error, Errors("  moods:\n" + gauges));

    [Fact]
    public void Zones_not_written_as_a_map_is_one_error() =>
        Assert.Equal(
            [
                "`zones` is a map of zones, each with its bound and its trait (decision 180): `zones: { starving: { from: 0, look: { name: Starving } } }`.",
            ],
            Errors("  moods:\n    calm: { zones: [ a ] }")
        );

    [Fact]
    public void A_zones_trait_is_a_trait_with_its_words()
    {
        var data = TestSims.Load(
            Units
                + Gauges.Replace(
                    "serene: { from: 60 }",
                    "serene: { from: 60, modifiers: [ { stat: moods.grit, flat: 5 } ] }",
                    StringComparison.Ordinal
                )
        );
        var serene = data.ZoneTrait(data.Find<GaugeEntry>("moods.calm"), 2);

        Assert.Same(data.Find<TraitEntry>("serene"), serene);
        Assert.Equal(
            ["modifier: moods.grit flat 5 %"],
            data.TraitTree(serene).AsValueEnumerable().Select(static l => l.Text).ToArray()
        );
        Assert.Throws<ArgumentOutOfRangeException>(() => data.ZoneTrait(data.Find<GaugeEntry>("moods.calm"), 3));
    }

    [Fact]
    public void A_zone_and_a_named_trait_cant_share_a_name() =>
        Assert.Contains(
            Load(("data.yaml", Units + Gauges + "\ntraits:\n  types:\n    serene: {}\n")).Errors,
            static e => e.StartsWith("`serene` is already in `traits` at data.yaml:17", StringComparison.Ordinal)
        );

    [Fact]
    public void A_zones_trait_cant_be_included()
    {
        var text = (Units + Gauges).Replace(
            "grit: { start: 20 } }",
            "grit: { start: 20 } }, include: [ serene ]",
            StringComparison.Ordinal
        );

        Assert.Contains(
            "`serene` is a zone of `moods.calm`: a unit has its trait only while in that zone (decision 180), so it can't be included.",
            Load(("data.yaml", text)).Errors
        );
    }

    [Fact]
    public void A_zones_trait_cant_bring_a_word_through_an_include()
    {
        var text =
            (Units + Gauges).Replace(
                "serene: { from: 60 }",
                "serene: { from: 60, include: [ quick ] }",
                StringComparison.Ordinal
            ) + "\ntraits:\n  types:\n    quick: { mobile: { speed: 3 } }\n";

        Assert.Contains(
            "`serene` holds `mobile`, which a unit can't gain or lose in play yet (decision 154): a zone's trait holds `modifiers` for now.",
            Load(("data.yaml", text)).Errors
        );
    }

    [Fact]
    public void A_zones_look_is_named_where_the_zone_is_written() =>
        Assert.Contains(
            "`gauges.moods.calm.zones.raging` needs `name` in its `look`.",
            Load(("data.yaml", Units + Gauges + "\ntraits:\n  look_schema: { name: text }\n")).Errors
        );

    [Fact]
    public void A_units_traits_list_the_zones_it_is_in()
    {
        var data = TestSims.Load(
            Units
                + Gauges.Replace(
                    "serene: { from: 60 }",
                    "serene: { from: 60, modifiers: [ { stat: moods.grit, flat: 5 } ] }",
                    StringComparison.Ordinal
                )
        );
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), 1));
        Watcher? watcher = null;
        sim.Add(setup => watcher = new Watcher(setup));
        sim.Step();
        sim.Step();

        var lines = sim.TraitsOf(watcher!.Seen[0].Change.Entity); // !: Add ran the factory

        Assert.Equal(("serene", "zone of moods.calm"), (lines[^1].Text, lines[^1].Source));
        Assert.Equal("modifier: moods.grit flat 5 %", lines[^1].Children[0].Text);
        Assert.Equal(lines.Count - 1, sim.TraitsOf(sim.Content.PrefabOf(data.Find<UnitEntry>("sage"))).Count); // the prefab is in no zone
    }

    [Fact]
    public void A_units_traits_have_no_zone_before_its_first_tick()
    {
        using var sim = new Sim(1, Loaded, SimStart.Empty);
        var sage = sim.World.Spawn(sim.Content.PrefabOf(Loaded.Find<UnitEntry>("sage")));

        Assert.DoesNotContain(sim.TraitsOf(sage), static l => l.Source.StartsWith("zone", StringComparison.Ordinal));
    }

    [Fact]
    public void An_entity_of_no_entry_is_refused()
    {
        using var sim = Sages(1);

        var error = Assert.Throws<ArgumentException>(() => sim.TraitsOf(sim.World.CreateEntity()));

        Assert.StartsWith("The entity is neither an entry's prefab nor spawned from one", error.Message);
    }

    [Fact]
    public void A_gauge_id_of_another_load_is_refused() =>
        Assert.Throws<InvalidOperationException>(() =>
            Loaded.ZoneTrait(TestSims.Load(Units + Gauges).Find<GaugeEntry>("moods.calm"), 0)
        );

    [Fact]
    public void A_stat_of_a_word_not_implemented_yet_is_new_and_left_out()
    {
        var load = GameData.Load(
            [("data.yaml", Units + "\ngauges:\n  mood:\n    calm: { zones: { a: { from: 0 } } }\n")],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

        Assert.NotNull(load.Data); // decision 169: planned, not wrong
        Assert.Contains(
            load.Diagnostics,
            static d =>
                d.Severity == Severity.New && d.Message == "`mood.calm` isn't implemented yet: did you mean `moods`?"
        );
        using var sim = new Sim(1, load.Data, SimStart.Empty.Spawn(load.Data.Find<UnitEntry>("sage"), 1));
        sim.Step(); // the gauge has no unit, and the sim runs
    }

    [Theory]
    [InlineData(-1, 0, 0)] // from none: the zone the value is in
    [InlineData(-1, 5_000, 1)]
    [InlineData(-1, 9_000, 2)]
    [InlineData(0, 4_000, 1)] // up at the bound
    [InlineData(0, 6_500, 2)] // up two at once
    [InlineData(1, 3_900, 1)] // down only past the margin
    [InlineData(1, 3_799, 0)]
    [InlineData(2, 5_800, 2)]
    [InlineData(2, 100, 0)] // down two at once
    public void A_zone_goes_up_at_a_bound_and_down_past_the_margin(int from, int value, int to) =>
        Assert.Equal(to, ThresholdsSystem.Zone([0, 4_000, 6_000], 200, from, value));

    [Fact]
    public void Each_unit_enters_its_first_zone_on_its_first_tick()
    {
        var (sim, watcher) = Watched(3);
        using var _ = sim;

        sim.Step(); // the threshold pass places every unit
        sim.Step(); // the watcher reads them

        Assert.Equal(3, watcher.Seen.Count);
        Assert.All(watcher.Seen, seen => Assert.Equal((2L, -1, 2), (seen.Tick, seen.Change.From, seen.Change.To))); // serene
        Assert.Equal([1L, 2, 3], watcher.Seen.AsValueEnumerable().Select(static s => s.Change.Unit.Value).ToArray());
        Assert.All(watcher.Seen, seen => Assert.Equal(0, seen.Change.Gauge));
    }

    [Fact]
    public void Identical_units_starting_at_a_bound_start_in_the_same_zone()
    {
        // calm at 60 %, serene's bound, losing half a sim unit a tick: by phase, half the units lose
        // their first point on tick 1. Placed before the decay (decision 164), all start serene.
        var data = TestSims.Load(
            Units.Replace(
                "calm: { start: 70, decay: { amount: 1, every: 1s } }",
                "calm: { start: 60, decay: { amount: 1, every: 10s } }",
                StringComparison.Ordinal
            ) + Gauges
        );
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), 4));
        Watcher? watcher = null;
        sim.Add(setup => watcher = new Watcher(setup));

        sim.Step();
        sim.Step();

        Assert.Equal(4, watcher!.Seen.Count); // !: Add ran the factory
        Assert.All(watcher.Seen, s => Assert.Equal((2L, -1, 2), (s.Tick, s.Change.From, s.Change.To))); // serene, from none
    }

    [Fact]
    public void A_unit_spawned_later_is_placed_from_its_starting_value_on_its_tick()
    {
        var data = TestSims.Load(
            Units.Replace(
                "calm: { start: 70, decay: { amount: 1, every: 1s } }",
                "calm: { start: 60, decay: { amount: 1, every: 10s } }",
                StringComparison.Ordinal
            ) + Gauges
        );
        using var sim = new Sim(1, data, SimStart.Empty);
        var sage = sim.Content.PrefabOf(data.Find<UnitEntry>("sage"));
        Watcher? watcher = null;
        sim.Add(setup => new Spawner(setup.World, sage, onTick: 5, count: 4));
        sim.Add(setup => watcher = new Watcher(setup));

        for (var tick = 0; tick < 6; tick++)
            sim.Step();

        Assert.Equal(4, watcher!.Seen.Count); // !: Add ran the factory
        Assert.All(watcher.Seen, s => Assert.Equal((6L, -1, 2), (s.Tick, s.Change.From, s.Change.To))); // placed on tick 5, read on 6
    }

    // Spawns units in the middle of a tick, as a game's recruitment would.
    private sealed class Spawner(World world, Entity prefab, long onTick, int count) : ISystem
    {
        public void Run(in Tick tick)
        {
            if (tick.Number == onTick)
                world.Spawn(prefab, new Entity[count]);
        }
    }

    [Fact]
    public void A_change_comes_on_the_tick_the_value_passes_the_margin()
    {
        // calm loses exactly 5 a tick (100 every 20, reduced): 7_000 - 5t, below serene's 6_000
        // minus the 200 margin at t = 241; the watcher reads it the tick after.
        var (sim, watcher) = Watched(1);
        using var _ = sim;

        for (var tick = 0; tick < 260; tick++)
            sim.Step();

        Assert.Equal(
            [(2L, -1, 2), (242L, 2, 1)],
            watcher.Seen.AsValueEnumerable().Select(static s => (s.Tick, s.Change.From, s.Change.To)).ToArray()
        );
    }

    [Fact]
    public void A_unit_at_a_bound_doesnt_flicker()
    {
        var (sim, watcher) = Watched(1);
        using var _ = sim;
        for (var tick = 0; tick < 241; tick++)
            sim.Step(); // 5_795: tense
        var calm = sim.Content.KeyOf(Mood("calm"));
        var unit = watcher.Seen[0].Change.Entity;

        // Up to 6_000 (serene), then back and forth around it, never below 5_800: within the margin.
        Nudge(sim, unit, calm, +210);
        sim.Step();
        for (var tick = 0; tick < 9; tick++)
        {
            Nudge(sim, unit, calm, tick % 2 == 0 ? -150 : +150);
            sim.Step();
        }
        sim.Step(); // the watcher reads the last tick's

        Assert.Equal(
            [(-1, 2), (2, 1), (1, 2)], // none → serene, → tense, → serene once: not back down within the margin
            watcher.Seen.AsValueEnumerable().Select(static s => (s.Change.From, s.Change.To)).ToArray()
        );
    }

    private static WordKey<MoodData> Mood(string key)
    {
        foreach (var unit in Loaded.Entries<UnitEntry>())
        {
            foreach (var (mood, _) in unit.Traits.Keyed<MoodData>())
            {
                if (Loaded.Key(mood) == key)
                    return mood;
            }
        }

        throw new InvalidOperationException($"No unit has the mood {key}.");
    }

    // What an effect would do: change the stat's value between ticks, within its limits.
    private static void Nudge(Sim sim, Entity unit, Entity stat, int delta)
    {
        var value = sim.World.Get<Loum.Ecs.StatValue>(unit, stat).Value;
        sim.World.Set(unit, stat, new Loum.Ecs.StatValue { Value = value + delta });
    }

    [Fact]
    public void Only_units_with_the_stat_have_a_zone()
    {
        using var sim = new Sim(
            1,
            Loaded,
            SimStart.Empty.Spawn(Loaded.Find<UnitEntry>("sage"), 2).Spawn(Loaded.Find<UnitEntry>("rock"), 3)
        );
        var calm = sim.Content.PrefabOf(Loaded.Find<GaugeEntry>("moods.calm"));

        sim.Step();

        using var query = sim.World.Query().With<GaugeZone>(calm, Access.Read).Build();
        Assert.Equal(2, query.Count());
    }

    [Fact]
    public void A_system_builds_a_gauges_query_from_its_entity()
    {
        using var sim = new Sim(
            1,
            Loaded,
            SimStart.Empty.Spawn(Loaded.Find<UnitEntry>("sage"), 2).Spawn(Loaded.Find<UnitEntry>("rock"), 3)
        );
        Finder? finder = null;
        sim.Add(setup => finder = new Finder(setup));

        sim.Step();
        sim.Step();

        Assert.Equal(2, finder!.Placed); // !: Add ran the factory; the two sages, placed on the first tick
    }

    // Counts the units with a zone in `moods.calm`, through a query on the gauge's entity.
    private sealed class Finder(SystemSetup setup) : ISystem
    {
        private readonly Query _zones = setup
            .World.Query()
            .With<GaugeZone>(setup.EntityOf(Loaded.Find<GaugeEntry>("moods.calm")), Access.Read)
            .Build();

        public int Placed { get; private set; }

        public void Run(in Tick tick)
        {
            Placed = 0;
            foreach (var chunk in _zones)
            {
                foreach (var zone in chunk.Field<GaugeZone>(0))
                    Placed += zone.Index >= 0 ? 1 : 0;
            }
        }
    }

    [Fact]
    public void A_unit_whose_stat_comes_from_its_faction_has_a_zone()
    {
        var data = TestSims.Load(
            Units.Replace(
                "orc: { is: brute, traits: {} }",
                "orc: { is: brute, traits: { moods: { calm: { start: 30 } } } }",
                StringComparison.Ordinal
            ) + Gauges
        );
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("rock"), 2)); // rock writes no mood
        var calm = sim.Content.PrefabOf(data.Find<GaugeEntry>("moods.calm"));

        sim.Step();

        using var query = sim.World.Query().With<GaugeZone>(calm, Access.Read).Build();
        var zones = new List<int>();
        foreach (var chunk in query)
        {
            foreach (var zone in chunk.Field<GaugeZone>(0))
                zones.Add(zone.Index);
        }
        Assert.Equal([0, 0], zones); // raging: 30 % is below tense's 40 %
    }

    [Fact]
    public void A_word_of_stats_giving_limits_past_100_percent_is_refused()
    {
        var data = TestSims.Load(Units + "\n    spark: { is: orc, traits: { sparks: { hot: { max: 20000 } } } }\n");

        var error = Assert.Throws<InvalidOperationException>(() => new Sim(1, data, SimStart.Empty));

        Assert.Equal("A word of stats runs from 0 to 100 %, 0 to 10_000: these limits are 0 to 20000.", error.Message);
    }

    [Fact]
    public void A_gauge_over_a_stat_no_Bake_gives_is_refused()
    {
        var data = TestSims.Load(
            Units
                + "\n    hushed: { is: orc, traits: { silences: { deep: { depth: 1 } } } }\ngauges:\n  silences:\n    deep: { zones: { low: { from: 0 } } }\n"
        );

        var error = Assert.Throws<InvalidOperationException>(() => new Sim(1, data, SimStart.Empty));

        Assert.Equal(
            "`silences.deep` is a stat, but no Bake gives it with SetStat: its gauge would never have a unit.",
            error.Message
        );
    }

    [Fact]
    public void A_kind_of_event_the_sim_hasnt_is_refused()
    {
        using var sim = Sages(1);

        var error = Assert.Throws<InvalidOperationException>(() => sim.Add(setup => new Asker(setup)));

        Assert.Equal("The sim has no events of Int64: read a kind it publishes, such as ZoneChanged.", error.Message);
    }

    private sealed class Asker : ISystem
    {
        public Asker(SystemSetup setup) => setup.Events<long>();

        public void Run(in Tick tick) { }
    }
}
