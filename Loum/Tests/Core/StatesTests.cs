using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// States (decisions 158 to 163): read and checked at load, each unit's level kept by Loum's levels
/// pass after the decay, with a margin, its first level entered on its first tick, each change a
/// <see cref="LevelChanged"/> event.
/// </summary>
public sealed class StatesTests
{
    // 20 ticks a second. calm starts at 70 % and loses 1 % a second, 100 basis points per 20 ticks.
    private const string Units = """
        sim: { ticks_per_second: 20 }
        families:
          brute: { traits: {} }
        factions:
          orc: { is: brute, traits: {} }
        units:
          sage: { is: orc, traits: { moods: { calm: { start: 70, decay: { amount: 1, every: 1s } } } } }
          rock: { is: orc, traits: {} }
        """;

    private const string States = """

        states:
          temper: { stat: moods.calm, margin: 2, levels: { raging: 0, tense: 40, serene: 60 } }
        """;

    private static readonly GameData Loaded = TestSims.Load(Units + States);

    private static (GameData? Data, string[] Errors) Load(string text)
    {
        var load = GameData.Load(
            [("data.yaml", text)],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        return (
            load.Data,
            load.Diagnostics.AsValueEnumerable()
                .Where(static d => d.Severity == Severity.Error)
                .Select(static d => d.Message)
                .ToArray()
        );
    }

    private static string[] Errors(string states) => Load(Units + "\nstates:\n" + states).Errors;

    private static Sim Sages(int count) => new(1, Loaded, SimStart.Empty.Spawn(Loaded.Find<UnitEntry>("sage"), count));

    // A system reading every level change, as a game's or a presenter's would.
    private sealed class Watcher(SystemSetup setup) : ISystem
    {
        private readonly EventReader<LevelChanged> _changes = setup.Events<LevelChanged>();

        public List<(long Tick, LevelChanged Change)> Seen { get; } = [];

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
    public void A_state_reads_its_stat_its_margin_and_its_levels()
    {
        var state = Loaded.Entry(Loaded.Find<StateEntry>("temper"));

        Assert.Equal("moods.calm", state.Stat.ToString());
        Assert.Equal(200, state.Margin); // 2 %, in basis points
        Assert.Equal([("raging", 0L), ("tense", 4_000L), ("serene", 6_000L)], state.Levels.Items.ToArray());
    }

    [Theory]
    [InlineData("  t: { stat: moods.clam, levels: { a: 0 } }", "`moods.clam` isn't a mood: did you mean `calm`?")]
    [InlineData(
        "  t: { stat: vitals.stamina, levels: { a: 0 } }",
        "`vitals`'s keys aren't stats: `vitals.stamina` names no stat."
    )]
    [InlineData(
        "  t: { stat: moods.calm.decay, levels: { a: 0 } }",
        "`moods.calm.decay` names the stat's `decay`: `stat` reads a stat's value, `moods.calm`."
    )]
    [InlineData("  t: { stat: moods, levels: { a: 0 } }", "`moods` isn't a stat: write `word.key`, as `needs.hunger`.")]
    [InlineData("  t: { stat: \"moods.calm\", levels: { a: 0 } }", "`stat` is a stat: `word.key`, as `needs.hunger`.")]
    [InlineData(
        "  t: { stat: moods.calm, levels: [ a ] }",
        "`levels` is a map of names to numbers: `{ starving: 0, hungry: 20 }`."
    )]
    [InlineData("  t: { stat: moods.calm, levels: { Low: 0 } }", "`Low` isn't snake_case")]
    [InlineData("  t: { stat: moods.calm, levels: { a: 101 } }", "`a` is 101: it's between 0 and 100.")]
    public void A_stat_or_levels_the_data_cant_mean_are_errors_at_their_line(string state, string error) =>
        Assert.Contains(Errors(state), e => e.StartsWith(error, StringComparison.Ordinal));

    [Theory]
    [InlineData("  t: { stat: moods.calm, levels: {} }", "A state needs at least one level.")]
    [InlineData(
        "  t: { stat: moods.calm, levels: { a: 10, b: 20 } }",
        "The first level, `a`, starts at the stat's minimum: 0, not 10 %."
    )]
    [InlineData(
        "  t: { stat: moods.calm, levels: { a: 0, b: 30, c: 30 } }",
        "`c` starts at 30 %, not above `b`: each level starts above the one before."
    )]
    [InlineData(
        "  t: { stat: moods.calm, levels: { a: 0 } }\n  u: { stat: moods.calm, levels: { a: 0 } }",
        "`a` is a level of `t` too: level names are unique across states."
    )]
    [InlineData(
        "  t: { stat: moods.calm, margin: 20, levels: { a: 0, b: 20, c: 60 } }",
        "A margin of 20 % is as wide as `a`, 20 %: a unit that left it would never come back down; make the margin narrower than every level."
    )]
    [InlineData(
        "  t: { stat: moods.calm, margin: 12.5, levels: { a: 0, b: 50, c: 60 } }",
        "A margin of 12.5 % is as wide as `b`, 10 %: a unit that left it would never come back down; make the margin narrower than every level."
    )]
    public void The_headers_rules_for_levels_are_checked(string states, string error) =>
        Assert.Equal([error], Errors(states));

    [Fact]
    public void A_states_while_is_planned_not_an_error()
    {
        var load = GameData.Load(
            [
                (
                    "data.yaml",
                    Units + States.Replace("serene: 60 } }", "serene: 60 }, while: [] }", StringComparison.Ordinal)
                ),
            ],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

        Assert.NotNull(load.Data);
        Assert.Contains(
            load.Diagnostics,
            d => d.Severity == Severity.New && d.Message.Contains("while", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void A_stat_of_a_word_not_implemented_yet_is_new_and_left_out()
    {
        var load = GameData.Load(
            [("data.yaml", Units + "\nstates:\n  t: { stat: mood.calm, levels: { a: 0 } }\n")],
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
        sim.Step(); // the state has no unit, and the sim runs
    }

    [Theory]
    [InlineData(-1, 0, 0)] // from none: the level the value is in
    [InlineData(-1, 5_000, 1)]
    [InlineData(-1, 9_000, 2)]
    [InlineData(0, 4_000, 1)] // up at the bound
    [InlineData(0, 6_500, 2)] // up two at once
    [InlineData(1, 3_900, 1)] // down only past the margin
    [InlineData(1, 3_799, 0)]
    [InlineData(2, 5_800, 2)]
    [InlineData(2, 100, 0)] // down two at once
    public void A_level_goes_up_at_a_bound_and_down_past_the_margin(int from, int value, int to) =>
        Assert.Equal(to, LevelsSystem.Level([0, 4_000, 6_000], 200, from, value));

    [Fact]
    public void Each_unit_enters_its_first_level_on_its_first_tick()
    {
        var (sim, watcher) = Watched(3);
        using var _ = sim;

        sim.Step(); // the levels pass places every unit
        sim.Step(); // the watcher reads them

        Assert.Equal(3, watcher.Seen.Count);
        Assert.All(watcher.Seen, seen => Assert.Equal((2L, -1, 2), (seen.Tick, seen.Change.From, seen.Change.To))); // serene
        Assert.Equal([1L, 2, 3], watcher.Seen.AsValueEnumerable().Select(static s => s.Change.Unit.Value).ToArray());
        Assert.All(watcher.Seen, seen => Assert.Equal(0, seen.Change.State));
    }

    [Fact]
    public void Identical_units_starting_at_a_bound_start_in_the_same_level()
    {
        // calm at 60 %, serene's bound, losing half a sim unit a tick: by phase, half the units lose
        // their first point on tick 1. Placed before the decay (decision 164), all start serene.
        var data = TestSims.Load(
            Units.Replace(
                "calm: { start: 70, decay: { amount: 1, every: 1s } }",
                "calm: { start: 60, decay: { amount: 1, every: 10s } }",
                StringComparison.Ordinal
            ) + States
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
            ) + States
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
    public void Only_units_with_the_stat_have_a_level()
    {
        using var sim = new Sim(
            1,
            Loaded,
            SimStart.Empty.Spawn(Loaded.Find<UnitEntry>("sage"), 2).Spawn(Loaded.Find<UnitEntry>("rock"), 3)
        );
        var temper = sim.Content.PrefabOf(Loaded.Find<StateEntry>("temper"));

        sim.Step();

        using var query = sim.World.Query().With<StateLevel>(temper, Access.Read).Build();
        Assert.Equal(2, query.Count());
    }

    [Fact]
    public void A_system_builds_a_states_query_from_its_entity()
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

    // Counts the units with a level in `temper`, through a query on the state's entity.
    private sealed class Finder(SystemSetup setup) : ISystem
    {
        private readonly Query _levels = setup
            .World.Query()
            .With<StateLevel>(setup.EntityOf(Loaded.Find<StateEntry>("temper")), Access.Read)
            .Build();

        public int Placed { get; private set; }

        public void Run(in Tick tick)
        {
            Placed = 0;
            foreach (var chunk in _levels)
            {
                foreach (var level in chunk.Field<StateLevel>(0))
                    Placed += level.Index >= 0 ? 1 : 0;
            }
        }
    }

    [Fact]
    public void A_unit_whose_stat_comes_from_its_faction_has_a_level()
    {
        var data = TestSims.Load(
            Units.Replace(
                "orc: { is: brute, traits: {} }",
                "orc: { is: brute, traits: { moods: { calm: { start: 30 } } } }",
                StringComparison.Ordinal
            ) + States
        );
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("rock"), 2)); // rock writes no mood
        var temper = sim.Content.PrefabOf(data.Find<StateEntry>("temper"));

        sim.Step();

        using var query = sim.World.Query().With<StateLevel>(temper, Access.Read).Build();
        var levels = new List<int>();
        foreach (var chunk in query)
        {
            foreach (var level in chunk.Field<StateLevel>(0))
                levels.Add(level.Index);
        }
        Assert.Equal([0, 0], levels); // raging: 30 % is below tense's 40 %
    }

    [Fact]
    public void A_word_of_stats_giving_limits_past_100_percent_is_refused()
    {
        var data = TestSims.Load(Units + "\n  spark: { is: orc, traits: { sparks: { hot: { max: 20000 } } } }\n");

        var error = Assert.Throws<InvalidOperationException>(() => new Sim(1, data, SimStart.Empty));

        Assert.Equal("A word of stats runs from 0 to 100 %, 0 to 10_000: these limits are 0 to 20000.", error.Message);
    }

    [Fact]
    public void A_state_over_a_stat_no_Bake_gives_is_refused()
    {
        var data = TestSims.Load(
            Units
                + "\n  hushed: { is: orc, traits: { silences: { deep: { depth: 1 } } } }\nstates:\n  quiet: { stat: silences.deep, levels: { low: 0 } }\n"
        );

        var error = Assert.Throws<InvalidOperationException>(() => new Sim(1, data, SimStart.Empty));

        Assert.Equal(
            "`silences.deep` is a stat, but no Bake gives it with SetStat: the state `quiet` would never have a unit.",
            error.Message
        );
    }

    [Fact]
    public void A_kind_of_event_the_sim_hasnt_is_refused()
    {
        using var sim = Sages(1);

        var error = Assert.Throws<InvalidOperationException>(() => sim.Add(setup => new Asker(setup)));

        Assert.Equal("The sim has no events of Int64: read a kind it publishes, such as LevelChanged.", error.Message);
    }

    private sealed class Asker : ISystem
    {
        public Asker(SystemSetup setup) => setup.Events<long>();

        public void Run(in Tick tick) { }
    }
}
