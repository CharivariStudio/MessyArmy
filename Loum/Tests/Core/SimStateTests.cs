using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;
using Loum.TestSupport;

namespace Loum.Tests.Core;

/// <summary>
/// Decision 386: what the sim itself holds lives in the world, one <see cref="SimState"/> on one
/// entity: the tick, the <see cref="SimId"/> counter and what its services remember between ticks.
/// </summary>
public sealed class SimStateTests
{
    // A faction's `while` and its average, read by units: every service with a memory runs.
    private const string Text = """
        sim: { ticks_per_second: 20 }
        families: { types: { brute: { traits: {} } } }
        factions:
          types:
            orc:
              is: brute
              traits: {}
              shared:
                average: [ calm.value ]
                while: [ { when: { has: raging }, grants: { include: [ fear ] } } ]
        units:
          types:
            sage:
              is: orc
              traits:
                include: [ calm, grit ]
                while: [ { when: { has: fear, scope: faction }, grants: { include: [ shaken ] } } ]
        traits:
          types:
            calm:
              stats:
                value:
                  start: 70
                  max: 100
                  margin: 2
                  decay: { amount: 7, every: 1s }
                  zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } }
            grit: { stats: { value: { start: 20, max: 100 } } }
            fear: { modifiers: [ { stat: grit.value, flat: 10 } ] }
            shaken: { modifiers: [ { stat: grit.value, flat: -5 } ] }
        """;

    private static readonly GameData Data = TestSims.Load(Text);

    [Theory]
    [InlineData(1UL)]
    [InlineData(ulong.MaxValue)]
    public void The_seed_is_held_in_the_world_for_a_save(ulong seed)
    {
        using var sim = new Sim(seed, Data, SimStart.Empty);

        Assert.Equal(seed, sim.World.Get<SimState>(sim.State.Entity).Seed);
    }

    // A tick with no unit crossing a zone: calm falls 0.35 a tick from 70, into raging, its last zone, about tick 92.
    private const int Quiet = 100;

    private static Sim New(int units = 8) => new(5, Data, SimStart.Empty.Spawn(Data.Find<UnitEntry>("sage"), units));

    // Its passes split, so each shows in its pool's count.
    private static Sim Split() =>
        SimColumns.NewSplit(5, Data, SimStart.Empty.Spawn(Data.Find<UnitEntry>("sage"), 8), 2, rowsPerWorker: 2);

    private static void StepTo(Sim sim, int tick)
    {
        while (sim.Tick < tick)
            sim.Step();
    }

    [Fact]
    public void A_new_sim_has_one_state_at_tick_0_with_its_start_counted()
    {
        using var sim = New();

        using var query = sim.World.Query().With<SimState>(Access.Read).Build();
        Assert.Equal(1, query.Count());
        var state = sim.State.Read();
        Assert.Equal(0, state.Tick);
        Assert.Equal(9, state.NextSimId); // 8 units, from 1
        Assert.Equal(8, state.Spawned);
        Assert.Equal(default, (state.StatsSeen, state.PlacingSeen, state.WhilesSeen));
        Assert.Equal(default, (state.VisitEvery, state.ViewsSettled, state.TypesSettled));
    }

    [Fact]
    public void The_sims_tick_is_the_states()
    {
        using var sim = New();

        StepTo(sim, 3);

        Assert.Equal(3, sim.State.Read().Tick);
        var state = sim.State.Read();
        state.Tick = 40;
        sim.State.Write(state);
        Assert.Equal(40, sim.Tick);
        sim.Step();
        Assert.Equal(41, sim.Tick);
    }

    [Fact]
    public void The_entity_holding_it_is_no_unit()
    {
        using var sim = New();

        using var units = sim.World.Query().With<SimId>(Access.Read).Build();

        Assert.Equal(8, units.Count());
        Assert.False(sim.World.Has<SimId>(sim.State.Entity));
    }

    [Fact]
    public void After_a_tick_every_service_has_seen_the_start_and_settled()
    {
        using var sim = New();

        sim.Step();

        var state = sim.State.Read();
        Assert.Equal((8L, 8L, 8L), (state.StatsSeen, state.PlacingSeen, state.WhilesSeen));
        Assert.Equal((false, true, true), (state.VisitEvery, state.ViewsSettled, state.TypesSettled));
    }

    [Fact]
    public void A_unit_spawned_between_two_ticks_shows_in_the_state_and_each_service_catches_up()
    {
        using var sim = New();
        sim.Step();

        sim.World.Spawn(sim.Content.PrefabOf(Data.Find<UnitEntry>("sage")));

        Assert.Equal(8, sim.State.Read().StatsSeen); // nobody has looked yet
        sim.Step();
        var state = sim.State.Read();
        Assert.Equal(9, state.Spawned);
        Assert.Equal((9L, 9L, 9L), (state.StatsSeen, state.PlacingSeen, state.WhilesSeen));
    }

    [Fact]
    public void A_rebuild_counts_a_unit_spawned_between_two_ticks_and_leaves_it_to_the_next_first_stats_pass()
    {
        // Decision 451: the rebuild leaves the unit as spawned, so what the first pass saw is still the last tick's.
        using var sim = New();
        sim.Step();
        sim.World.Spawn(sim.Content.PrefabOf(Data.Find<UnitEntry>("sage")));

        sim.Rebuild();

        var state = sim.State.Read();
        Assert.Equal((9L, 8L), (state.Spawned, state.StatsSeen));
        sim.Step();
        state = sim.State.Read();
        Assert.Equal((9L, 9L), (state.Spawned, state.StatsSeen));
    }

    [Fact]
    public void The_tick_is_refused_on_another_thread_and_after_dispose()
    {
        using var sim = New();
        Exception? refused = null;
        var other = new Thread(() => refused = Record.Exception(() => sim.Tick)); // never killing the test host

        other.Start();
        other.Join();

        Assert.IsType<InvalidOperationException>(refused);
        Assert.Contains("one thread at a time", refused.Message, StringComparison.Ordinal);
        sim.Dispose();
        Assert.Throws<ObjectDisposedException>(() => sim.Tick);
    }

    [Fact]
    public void A_full_visit_asked_for_lasts_until_the_next_tick_ends()
    {
        using var sim = New();
        sim.Step();
        var state = sim.State.Read();
        state.VisitEvery = true;

        sim.State.Write(state);
        sim.Step();

        Assert.False(sim.State.Read().VisitEvery);
    }

    [Fact]
    public void Two_runs_reach_the_same_state_at_1_and_4_threads()
    {
        using var one = new Sim(5, Data, SimStart.Empty.Spawn(Data.Find<UnitEntry>("sage"), 8), 1);
        using var four = SimColumns.NewSplit(5, Data, SimStart.Empty.Spawn(Data.Find<UnitEntry>("sage"), 8), 4, 2);

        StepTo(one, 100);
        StepTo(four, 100);

        Assert.Equal(one.State.Read(), four.State.Read());
    }

    // Decision 386: what's in the world is what each service reads. A flag set back makes the next
    // tick do what a new sim's first would, one more pass over the units than a quiet tick.
    [Theory]
    [InlineData(nameof(SimState.StatsSeen))]
    [InlineData(nameof(SimState.PlacingSeen))]
    [InlineData(nameof(SimState.WhilesSeen))]
    [InlineData(nameof(SimState.VisitEvery))]
    [InlineData(nameof(SimState.ViewsSettled))]
    [InlineData(nameof(SimState.TypesSettled))]
    public void Each_thing_a_service_remembers_is_read_from_the_state(string field)
    {
        using var kept = Split();
        using var forgot = Split();
        StepTo(kept, Quiet);
        StepTo(forgot, Quiet);
        var state = forgot.State.Read();
        switch (field)
        {
            case nameof(SimState.StatsSeen):
                state.StatsSeen = 0;
                break;
            case nameof(SimState.PlacingSeen):
                state.PlacingSeen = 0;
                break;
            case nameof(SimState.WhilesSeen):
                state.WhilesSeen = 0;
                break;
            case nameof(SimState.VisitEvery):
                state.VisitEvery = true;
                break;
            case nameof(SimState.ViewsSettled):
                state.ViewsSettled = false;
                break;
            default:
                state.TypesSettled = false;
                break;
        }
        forgot.State.Write(state);
        var (keptBefore, forgotBefore) = (kept.Workers.SplitPasses, forgot.Workers.SplitPasses);

        kept.Step();
        forgot.Step();

        Assert.True(forgot.Workers.SplitPasses - forgotBefore > kept.Workers.SplitPasses - keptBefore);
    }
}
