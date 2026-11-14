using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;
using Loum.TestSupport;

namespace Loum.Tests.Core;

/// <summary>
/// Decision 382's test, before any save exists: every <c>[Derived]</c> column kept, zeroed and
/// rebuilt comes back equal, and no saved column moves, the remainders among them; a column that
/// wouldn't is really state. On data reaching every source of a modifier, at many ticks, at 1 and 4
/// threads.
/// </summary>
public sealed class RebuildTests
{
    // Every source of a modifier, moving all the time. calm falls while raging or tense would leave
    // it, and climbs back from raging: its zones flip again and again, its period changing with
    // them (a rate rescaling its remainder), each flip firing hooks that stack `famished` on a
    // sage and add a permanent modifier, and a family's `while`s that grant traits, one carrying
    // linked stats, started and put to sleep. orc holds morale as its own from load, which falls and
    // climbs back the same way, and `pride`, its own stat gained in play, gained and lost with it;
    // what orc holds passes down to its units; its average of calm grants `riot` too, and stacks
    // `scarred`, which a raging hermit also holds through a `while`. A whole rate (period 1) on
    // ease, a fraction on the others.
    private const string Text = """
        sim: { ticks_per_second: 20 }
        families:
          shared: { average: [ calm.value ] }
          types:
            brute:
              traits:
                modifiers: [ { stat: grit.value, flat: 2 } ]
                while:
                  - { when: { any: [ { has: serene }, { has: weak } ] }, grants: { include: [ restless ] } }
                  - { when: [ { has: restless }, { not: { has: strong } } ], grants: { include: [ steady ] } }
                  - { when: { stat: grit.value, at_least: 40, margin: 1 }, grants: { modifiers: [ { stat: ease.value, percent: 10 } ] } }
              shared: { modifiers: [ { stat: ease.value.decay, flat: 1 } ] }
        factions:
          shared: { average: [ calm.value ] }
          types:
            orc:
              is: brute
              traits: {}
              shared:
                include: [ flag, morale ]
                morale: { stats: { value: { start: 60, decay: { amount: 7, every: 3s } } } }
                modifiers: [ { stat: morale.value, flat: 5 } ]
                while:
                  - { when: { has: high }, grants: { include: [ pride ] } }
                  - { when: { has: tense }, grants: { include: [ riot ], modifiers: [ { stat: grit.value, flat: 3 } ] } }
                on_enter_tense: [ add: { traits: [ scarred ] } ]
            elf: { is: brute, traits: {} }
        units:
          types:
            sage:
              is: orc
              traits:
                include: [ calm, grit, ease ]
                calm: { stats: { value: { start: 70, decay: { amount: 7, every: 3s } } } }
                grit: { stats: { value: { start: 30, decay: { amount: 1, every: 2s } } } }
                on_enter_tense: [ add: { traits: [ famished ] }, add: { stat: grit.value, flat: 1 } ]
                on_enter_serene: [ remove: { traits: [ famished ] } ]
            hermit:
              is: orc
              traits:
                include: [ calm, grit, ease, morale ]
                calm: { stats: { value: { start: 62, decay: { amount: 3, every: 1s } } } }
                grit: { stats: { value: { start: 80, decay: { amount: 3, every: 1s } } } }
                while: [ { when: { has: raging }, grants: { include: [ scarred ] } } ]
            pup:
              is: elf
              traits:
                include: [ calm ]
                calm: { stats: { value: { start: 45, decay: { amount: 5, every: 2s } } } }
        traits:
          types:
            flag: { modifiers: [ { stat: ease.value, flat: 5 } ] }
            riot: { modifiers: [ { stat: grit.value, flat: 10 } ] }
            steady: { modifiers: [ { stat: calm.value, percent: 5 } ] }
            famished: { modifiers: [ { stat: grit.value, flat: 5 }, { stat: calm.value.max, flat: -1 } ] }
            scarred: { stacks: 3, modifiers: [ { stat: grit.value, flat: 10 } ] }
            restless:
              modifiers: [ { stat: grit.value, flat: -4 } ]
              stats:
                value:
                  start: 90
                  max: 100
                  decay: { amount: 9, every: 2s }
                  zones:
                    quiet: { from: 0 }
                    wild: { from: 50, modifiers: [ { stat: grit.value, flat: 3 } ] }
                unease: { start: 30, max: 100, decay: { amount: 3, every: 2s } }
            pride:
              stats:
                value:
                  start: 40
                  max: 100
                  decay: { amount: 10, every: 1s }
                  zones: { meek: { from: 0 }, proud: { from: 20 } }
            morale:
              stats:
                value:
                  start: 0
                  max: 100
                  margin: 2
                  zones:
                    low: { from: 0, modifiers: [ { stat: morale.value.decay, flat: -11 } ] }
                    high: { from: 50 }
            calm:
              stats:
                value:
                  start: 0
                  max: 100
                  margin: 2
                  zones:
                    raging: { from: 0, modifiers: [ { stat: calm.value.decay, flat: -11 } ] }
                    tense: { from: 40, modifiers: [ { stat: grit.value, flat: -5 } ] }
                    serene: { from: 60, modifiers: [ { stat: grit.value, percent: 10 }, { stat: grit.value.min, flat: 1 } ] }
            grit:
              stats:
                value:
                  start: 0
                  max: 100
                  margin: 1
                  zones:
                    weak: { from: 0, modifiers: [ { stat: calm.value, flat: -3 } ] }
                    firm: { from: 25 }
                    strong: { from: 50, modifiers: [ { stat: calm.value, percent: -10 } ] }
            ease: { stats: { value: { start: 90, max: 100, decay: { amount: 1, every: 1s } } } }
        """;

    private static readonly GameData Data = TestSims.Load(Text);

    // Some ticks before the world has settled, and many around the flips.
    private static readonly int[] Checkpoints = [1, 2, 3, 20, 61, 123, 200, 277, 300, 342, 401, 512, 600, 777, 1_000];

    private static Sim New(GameData data, int threads = 1)
    {
        var start = SimStart
            .Empty.Spawn(data.Find<UnitEntry>("sage"), 31)
            .Spawn(data.Find<UnitEntry>("hermit"), 23)
            .Spawn(data.Find<UnitEntry>("pup"), 7);
        return new Sim(5, data, start, threads, rowsPerWorker: 4);
    }

    private static void StepTo(Sim sim, int tick)
    {
        while (sim.Tick < tick)
            sim.Step();
    }

    private static Entity Calm(Sim sim, GameData data) => sim.Content.KeyOf(data.Stat(new StatKey("calm", "value")));

    private static Entity Orc(Sim sim, GameData data) => sim.Content.CompanionOf(data.Find<FactionEntry>("orc"));

    private static List<Entity> Sages(Sim sim, GameData data)
    {
        var prefab = sim.Content.PrefabOf(data.Find<UnitEntry>("sage"));
        var units = new List<Entity>();
        using var query = sim.World.Query().With<SimId>(Access.Read).With<OwnPrefab>(Access.Read).Build();
        foreach (var chunk in query)
        {
            if (chunk.Shared<OwnPrefab>(1).Prefab == prefab)
                units.AddRange(chunk.Entities.ToArray());
        }
        return units;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Every_derived_column_comes_back_equal_and_no_saved_column_moves(int threads)
    {
        using var sim = New(Data, threads);

        foreach (var tick in Checkpoints)
        {
            StepTo(sim, tick);
            var before = SimColumns.Of(sim);
            SimColumns.ZeroDerived(sim);
            Assert.NotEmpty(SimColumns.Of(sim).Differences(before)); // the zeroing did something

            sim.Rebuild();

            SimColumns.Of(sim).RequireSame(before, $"rebuilt at tick {tick}");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_sim_rebuilt_goes_on_as_the_same_sim_never_rebuilt(int threads)
    {
        using var rebuilt = New(Data, threads);
        using var left = New(Data, threads);

        foreach (var tick in Checkpoints)
        {
            StepTo(rebuilt, tick);
            StepTo(left, tick);
            SimColumns.Of(rebuilt).RequireSame(SimColumns.Of(left), $"at tick {tick}");
            SimColumns.ZeroDerived(rebuilt);
            rebuilt.Rebuild();
        }
    }

    [Fact]
    public void The_data_reaches_every_source_the_rebuild_reads()
    {
        using var sim = New(Data);
        var orc = Orc(sim, Data);
        var seen = new HashSet<string>();
        foreach (var tick in Checkpoints)
        {
            StepTo(sim, tick);
            var columns = SimColumns.Of(sim);
            foreach (var row in columns.Rows)
            {
                if (row.Column == "PassedMods" && row.Values.AsSpan(0, row.Values.Length - 1).IndexOfAnyExcept(0L) >= 0)
                    seen.Add("what a type passes down");
                if (row.Column == nameof(Stacks) && row.Entity == orc)
                    seen.Add("stacks on a type");
                if (row.Column == nameof(StatFlat) && row.Entity == orc && row.Values[0] != 0)
                    seen.Add("a modifier on a type's own stat");
                if (row.Column == nameof(OwnMods) && row.Values[1] != 0)
                    seen.Add("a value's percent on a unit's own sums");
                if (row.Column == nameof(OwnMods) && row.Values[2] != 0)
                    seen.Add("a rate on a unit's own sums");
                if (row.Column == nameof(OwnMods) && row.Values[6] != 0)
                    seen.Add("a limit on a unit's own sums");
                if (row.Column == nameof(Stacks) && row.Values[0] > 1)
                    seen.Add("stacks");
                if (row.Column == "StartedStats" && row.Values[0] != 0)
                    seen.Add("a linked stat started");
                if (row.Column == "StartedStats" && row.Values[0] == 0)
                    seen.Add("a linked stat asleep");
                if (row.Column == nameof(StatEvery) && row.Values[0] == 1)
                    seen.Add("a whole rate");
                if (row.Column == nameof(StatAcc) && row.Values[0] != 0)
                    seen.Add("a remainder");
            }
            var pride = sim.Content.KeyOf(Data.Stat(new StatKey("pride", "value")));
            seen.Add(columns.Value(nameof(StatEvery), orc, pride)[0] == 0 ? "pride lost" : "pride held");
        }

        Assert.Equal(
            [
                "a limit on a unit's own sums",
                "a linked stat asleep",
                "a linked stat started",
                "a modifier on a type's own stat",
                "a rate on a unit's own sums",
                "a remainder",
                "a value's percent on a unit's own sums",
                "a whole rate",
                "pride held",
                "pride lost",
                "stacks",
                "stacks on a type",
                "what a type passes down",
            ],
            seen.AsValueEnumerable().Order().ToArray()
        );
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_new_sim_given_the_saved_columns_rebuilds_the_derived_ones_with_nothing_of_the_old_one(int threads)
    {
        // What a load is, without a file: nothing of the old sim's C# side comes along.
        foreach (var tick in new[] { 1, 61, 300, 512, 1_000 })
        {
            using var running = New(Data, threads);
            StepTo(running, tick);
            using var loaded = New(Data, threads);
            var saved = SimColumns.Of(running, spent: true);

            saved.CopySavedTo(loaded);
            loaded.Rebuild();

            SimColumns.Of(loaded, spent: true).RequireSame(saved, $"loaded at tick {tick}");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_new_sim_given_the_saved_columns_goes_on_as_the_old_one_but_for_what_nothing_reads(int threads)
    {
        // All but SeenTraits: a new sim's first tick visits every unit, each seeing there the bits no
        // `while` reads, which the old sim's units see only at their next visit (s3's continuation
        // test and decision 384's checksum are to settle that). No `chance` in this data: a new sim
        // counting its ticks from 0 rolls nothing differently.
        foreach (var tick in new[] { 1, 61, 300, 512, 1_000 })
        {
            using var running = New(Data, threads);
            StepTo(running, tick);
            using var loaded = New(Data, threads);
            SimColumns.Of(running).CopySavedTo(loaded);
            loaded.Rebuild();

            for (var ticks = 1; ticks <= 40; ticks++)
            {
                running.Step();
                loaded.Step();
                SimColumns
                    .Of(loaded)
                    .RequireSame(SimColumns.Of(running), $"{ticks} after {tick}", except: "SeenTraits");
            }
        }
    }

    [Fact]
    public void A_sim_that_never_ticked_has_nothing_to_rebuild_and_starts_as_it_would_have()
    {
        using var sim = New(Data);
        using var left = New(Data);
        var before = SimColumns.Of(sim);

        sim.Rebuild();

        SimColumns.Of(sim).RequireSame(before, "before any tick");
        Assert.All(Sages(sim, Data), unit => Assert.True(sim.World.Get<StatsDirty>(unit).Value));
        StepTo(sim, 3);
        StepTo(left, 3);
        SimColumns.Of(sim).RequireSame(SimColumns.Of(left), "after its first ticks");
    }

    [Fact]
    public void A_unit_spawned_between_two_ticks_is_left_by_the_rebuild_for_its_first_tick_to_compute()
    {
        // Decision 451: among units already computed, the ones spawned since the last tick are left as their spawn
        // made them, still marked, and the next tick's first pass computes them, as in the sim that never rebuilt.
        using var sim = New(Data);
        using var left = New(Data);
        StepTo(sim, 5);
        StepTo(left, 5);
        var prefab = sim.Content.PrefabOf(Data.Find<UnitEntry>("hermit"));
        var spawned = new Entity[3];
        sim.World.Spawn(prefab, spawned);
        left.World.Spawn(prefab, new Entity[3]);
        var before = SimColumns.Of(sim);

        sim.Rebuild();

        SimColumns.Of(sim).RequireSame(before, "after the rebuild");
        Assert.All(spawned, unit => Assert.True(sim.World.Get<StatsDirty>(unit).Value));
        Assert.All(Sages(sim, Data), unit => Assert.False(sim.World.Get<StatsDirty>(unit).Value));
        StepTo(sim, 8);
        StepTo(left, 8);

        SimColumns.Of(sim).RequireSame(SimColumns.Of(left), "three ticks on");
    }

    [Fact]
    public void A_remainder_is_lost_without_its_period_which_is_why_that_period_is_saved()
    {
        // Decision 382 first listed StatEvery as derived. Zeroed with the others, it reads "never
        // computed": each unit's remainder goes back to its phase.
        using var sim = New(Data);
        StepTo(sim, 124); // not a multiple of its period of 3: the remainder isn't at its phase
        var calm = Calm(sim, Data);
        var before = SimColumns.Of(sim);
        SimColumns.ZeroDerived(sim);
        foreach (var unit in Sages(sim, Data))
            sim.World.Set(unit, calm, default(StatEvery));

        sim.Rebuild();

        var after = SimColumns.Of(sim);
        Assert.Contains(
            Sages(sim, Data),
            unit => after.Value(nameof(StatAcc), unit, calm)[0] != before.Value(nameof(StatAcc), unit, calm)[0]
        );
    }

    [Fact]
    public void A_types_stat_gained_in_play_starts_again_without_its_period_which_says_it_had_started()
    {
        using var sim = New(Data);
        var pride = sim.Content.KeyOf(Data.Stat(new StatKey("pride", "value")));
        var orc = Orc(sim, Data);
        StepTo(sim, 21);
        var value = sim.World.Get<StatValue>(orc, pride).Value;
        Assert.NotEqual(4_000, value); // held, and falling from its start

        sim.World.Set(orc, pride, default(StatEvery));
        sim.Step();

        Assert.Equal(4_000 - 50, sim.World.Get<StatValue>(orc, pride).Value); // from its start, a tick's 10 / 20
    }

    [Fact]
    public void A_data_fix_changing_a_period_keeps_each_remainders_place_in_its_cycle_and_the_values()
    {
        // Decision 145's rule for a rate that changes, on a load as in play. A sage's calm falls 7
        // every 3 s at first, 700 / 60 ticks, period 3 (35 / 3); the fix makes it 2 every 7 s, 200 /
        // 140 ticks, period 7 (10 / 7).
        var fixedData = TestSims.Load(
            Text.Replace(
                "calm: { stats: { value: { start: 70, decay: { amount: 7, every: 3s } } } }",
                "calm: { stats: { value: { start: 70, decay: { amount: 2, every: 7s } } } }",
                StringComparison.Ordinal
            )
        );
        using var old = New(Data);
        StepTo(old, 20); // no sage has left serene yet: its own sums don't touch the rate
        var saved = SimColumns.Of(old);
        using var loaded = New(fixedData);
        var calm = Calm(loaded, fixedData);

        saved.CopySavedTo(loaded);
        loaded.Rebuild();

        foreach (var unit in Sages(loaded, fixedData))
        {
            var (acc, every) = (
                saved.Value(nameof(StatAcc), unit, calm)[0],
                saved.Value(nameof(StatEvery), unit, calm)[0]
            );
            Assert.Equal(3, every);
            Assert.Equal(7, loaded.World.Get<StatEvery>(unit, calm).Value);
            Assert.Equal(StatsSystem.Rescaled(acc, 3, 7), loaded.World.Get<StatAcc>(unit, calm).Value);
            Assert.InRange(loaded.World.Get<StatAcc>(unit, calm).Value, 0, 6);
            Assert.Equal(saved.Value(nameof(StatValue), unit, calm)[0], loaded.World.Get<StatValue>(unit, calm).Value);
        }
    }

    [Fact]
    public void Each_component_is_sorted_as_decision_382_lists_it()
    {
        using var sim = New(Data);
        var world = sim.World;

        foreach (
            var kind in new[]
            {
                world.KindOf<StatQ>(),
                world.KindOf<StatR>(),
                world.KindOf<StatMin>(),
                world.KindOf<StatMax>(),
                world.KindOf<StatFlat>(),
                world.KindOf<StatPercent>(),
                world.KindOf<OwnMods>(),
            }
        )
        {
            Assert.Equal(ComponentKind.Derived, kind);
        }
        foreach (
            var kind in new[]
            {
                world.KindOf<StatValue>(),
                world.KindOf<StatAcc>(),
                world.KindOf<StatEvery>(),
                world.KindOf<SimId>(),
                world.KindOf<StatsDirty>(),
                world.KindOf<GaugeZone>(),
                world.KindOf<TemplateAverage>(),
            }
        )
        {
            Assert.Equal(ComponentKind.State, kind);
        }
        Assert.Equal(ComponentKind.Sparse, world.KindOf<Stacks>());
        var (bits, companions) = (sim.Content.Bits, sim.Content.Companions);
        Assert.Equal(ComponentKind.SharedFixed, bits.Template.Kind);
        Assert.All(
            new[]
            {
                bits.Own,
                bits.Seen,
                bits.Holds,
                bits.Effects,
                bits.Started!.Value, // !: this data has linked stats
                companions.Live,
                companions.View,
                companions.Holds,
                companions.Passed,
                companions.PassedMods,
                companions.Thresholds,
                companions.Effects,
                companions.Removed,
            },
            words => Assert.Equal(ComponentKind.State, words.Kind)
        );
    }

    [Fact]
    public void A_rebuild_is_refused_once_disposed()
    {
        var disposed = New(Data);
        disposed.Dispose();

        Assert.Throws<ObjectDisposedException>(disposed.Rebuild);
    }

    [Fact]
    public void A_rebuild_is_refused_during_a_step()
    {
        using var stepping = New(Data);
        stepping.Add(_ => new RebuildingSystem(stepping));

        var refused = Assert.Throws<InvalidOperationException>(stepping.Step);

        Assert.Contains("Rebuild", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_rebuild_that_fails_leaves_the_sim_faulted_saying_so()
    {
        using var failing = New(Data);
        failing.World.Release();

        Assert.ThrowsAny<Exception>(failing.Rebuild);

        var refused = Assert.Throws<InvalidOperationException>(failing.Step);
        Assert.Contains("A rebuild failed", refused.Message, StringComparison.Ordinal);
    }

    // Played until orc has gained `pride` and lost it again: its derived columns of it are stale, read by nothing.
    private static Sim PrideLost(int threads)
    {
        var sim = New(Data, threads);
        var orc = Orc(sim, Data);
        var pride = sim.Content.KeyOf(Data.Stat(new StatKey("pride", "value")));
        var held = false;
        for (var tick = 0; tick < 10_000; tick++)
        {
            sim.Step();
            var now = sim.World.Get<StatEvery>(orc, pride).Value != 0;
            if (held && !now)
                return sim;
            held |= now;
        }
        sim.Dispose();
        throw new InvalidOperationException("orc never gained and lost pride in 10,000 ticks: pick another stat.");
    }

    [Fact]
    public void A_sim_whose_type_lost_its_own_stat_continues_across_a_load_its_stale_columns_left_out()
    {
        // Every source the rebuild reads, saved with orc's `pride` asleep: a load leaves its derived columns as the build
        // gave them, the sim that ran on as it last computed them, and the continuation leaves them out.
        Assert.Empty(SaveKit.Continuation(Data, PrideLost, static _ => { }, ticks: 60));
    }

    private sealed class RebuildingSystem(Sim sim) : ISystem
    {
        public void Run(in Tick tick) => sim.Rebuild();
    }
}
