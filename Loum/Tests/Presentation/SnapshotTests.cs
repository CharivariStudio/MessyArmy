using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Presentation;
using Loum.Tests.Authoring;
using Loum.Tests.Core;
using Loum.Tests.Support;

namespace Loum.Tests.Presentation;

/// <summary>
/// The snapshot (#104, "Reading the snapshot" in Docs/Architecture.md): built after a frame's steps, a channel's
/// values at the tick before the last and at the last, its change list covering every tick run, the same slot for
/// an entity from one snapshot to the next, and nothing allocated per tick. Tested on a stat, a channel the sim has
/// today, and on each unit's template, with its looks.
/// </summary>
[Collection(AllocationGuardCollection.Name)]
public sealed class SnapshotTests
{
    // 20 ticks a second: stamina loses 3 every 20 ticks, each unit on its own phase (StatsTests); calm never moves.
    private const string Data = """
        sim: { ticks_per_second: 20 }
        families:
          look_schema: { color: color }
          types:
            brute: { look: { color: "#102030" }, traits: {} }
        factions:
          look_schema: { color: color }
          types:
            orc: { look: { color: "#8C3C3C" }, is: brute, traits: {} }
        units:
          types:
            walker:
              is: orc
              traits:
                vitals:
                  stamina: { start: 1000, max: 1000, decay: { amount: 6, every: 2s } }
                  calm: { start: 50, max: 100 }
        """;

    private static readonly GameData Loaded = TestSims.Load(Data);

    private static TraitKey<VitalData> Vital(string key)
    {
        foreach (var (vital, _) in Loaded.Entries<UnitEntry>()[0].Traits.Keyed<VitalData>())
        {
            if (Loaded.Key(vital) == key)
                return vital;
        }
        throw new InvalidOperationException($"The walker has no vital {key}.");
    }

    private static SimSession Session(int walkers = 40) =>
        new(new Sim(1, Loaded, SimStart.Empty.Spawn(Loaded.Find<UnitEntry>("walker"), walkers)));

    // Each unit's stamina in the live sim, by SimId: what the snapshot must have copied.
    private static Dictionary<SimId, int> Live(SimSession session)
    {
        var sim = session.Sim;
        var key = sim.Content.KeyOf(Vital("stamina"));
        var values = new Dictionary<SimId, int>();
        using var query = sim.World.Query().With<SimId>(Access.Read).With<StatValue>(key, Access.Read).Build();
        foreach (var chunk in query)
        {
            foreach (var unit in chunk.Entities)
                values.Add(sim.World.Get<SimId>(unit), sim.World.GetStat(unit, key).Value);
        }
        return values;
    }

    private static Channel<int> Stamina(SimSession session)
    {
        var channel = session.Snapshot.Stat(session.Sim.Content.KeyOf(Vital("stamina")));
        session.Step(1); // a tick after its first copy, made as it's added
        return channel;
    }

    [Fact]
    public void A_step_gives_each_unit_its_value_at_the_tick_before_and_at_this_one()
    {
        using var session = Session();
        var stamina = Stamina(session);
        var before = Live(session);

        session.Step(1);

        var after = Live(session);
        Assert.Equal(40, session.Snapshot.Count);
        for (var slot = 0; slot < session.Snapshot.Count; slot++)
        {
            var id = session.Snapshot.Slots.IdOf(slot);
            Assert.Equal(before[id], stamina.Previous(slot));
            Assert.Equal(after[id], stamina.Current(slot));
        }
    }

    [Fact]
    public void The_change_list_after_one_step_holds_the_units_whose_value_moved_each_once()
    {
        using var session = Session();
        var stamina = Stamina(session);
        var before = Live(session);

        session.Step(1);

        var after = Live(session);
        var moved = Slots(session, id => before[id] != after[id]);
        Assert.NotEmpty(moved);
        Assert.True(moved.Length < 40, "some units' stamina held still this tick, their phase not yet passed");
        Assert.Equal(moved, Sorted(stamina.Changed));
    }

    [Fact]
    public void Several_steps_give_the_tick_before_the_last_and_a_change_list_covering_them_all()
    {
        using var session = Session();
        var stamina = Stamina(session);
        var start = Live(session);
        session.Sim.Step();
        session.Sim.Step();
        var beforeLast = Live(session);
        session.Sim.Step();
        var last = Live(session);
        // Back to the start: the same sim from the same seed, stepped by the session this time.
        using var stepped = Session();
        var channel = Stamina(stepped);

        stepped.Step(3);

        for (var slot = 0; slot < stepped.Snapshot.Count; slot++)
        {
            var id = stepped.Snapshot.Slots.IdOf(slot);
            Assert.Equal(beforeLast[id], channel.Previous(slot));
            Assert.Equal(last[id], channel.Current(slot));
        }
        // Moved over the three ticks, not only in the last one.
        Assert.Equal(Slots(stepped, id => start[id] != last[id]), Sorted(channel.Changed));
        Assert.NotEqual(Slots(stepped, id => beforeLast[id] != last[id]), Sorted(channel.Changed));
    }

    [Fact]
    public void A_still_value_is_in_no_change_list_and_a_unit_keeps_its_slot()
    {
        using var session = Session();
        var calm = session.Snapshot.Stat(session.Sim.Content.KeyOf(Vital("calm")));
        Assert.Equal(40, calm.Changed.Length); // its first copy, as it's added: each unit new
        Assert.Equal(calm.Current(7), calm.Previous(7));
        session.Step(1);
        var ids = Ids(session);

        session.Step(4);

        Assert.Equal(0, calm.Changed.Length);
        Assert.Equal(ids, Ids(session));
        Assert.Equal(50, calm.Current(0));
    }

    [Fact]
    public void Each_unit_reads_its_template_whose_parents_and_colors_are_the_datas()
    {
        using var session = Session(3);
        var looks = session.Looks;
        var snapshot = session.Snapshot;

        var walker = snapshot.Templates.Current(0);
        Assert.Equal(walker, snapshot.Templates.Current(1));
        Assert.Equal(walker, snapshot.Templates.Current(2));
        Assert.Equal(3, snapshot.Templates.Changed.Length); // the session's first snapshot: each unit new
        var orc = looks.ParentOf(walker);
        var brute = looks.ParentOf(orc);
        Assert.Equal(ContentLooks.None, looks.ParentOf(brute));
        Assert.Equal(3, looks.Count);
        Assert.False(looks.TryColor(walker, "color", out _)); // a unit's own look has none here
        Assert.True(looks.TryColor(orc, "color", out var orcColor));
        Assert.Equal(new LookColor(0x8C, 0x3C, 0x3C), orcColor);
        Assert.True(looks.TryColor(brute, "color", out var bruteColor));
        Assert.Equal(new LookColor(0x10, 0x20, 0x30), bruteColor);
    }

    [Fact]
    public void A_slot_or_template_that_isnt_there_is_refused()
    {
        using var session = Session(3);

        Assert.False(session.Snapshot.Templates.Has(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.Snapshot.Templates.Current(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.Snapshot.Templates.Previous(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.Snapshot.Slots.IdOf(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.Looks.ParentOf(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.Looks.TryColor(-1, "color", out _));
    }

    [Fact]
    public void The_snapshot_time_is_the_ticks_run_in_presenter_units()
    {
        using var session = Session(1);
        Assert.Equal(TimeSpan.Zero, session.Snapshot.Time.Elapsed);
        Assert.Equal(TimeSpan.FromMilliseconds(50), session.TickLength);

        session.Step(0);
        session.Step(30);

        Assert.Equal(TimeSpan.FromSeconds(1.5), session.Snapshot.Time.Elapsed);
        Assert.Equal(1.5, session.Snapshot.Time.Seconds);
        Assert.Equal(30, session.Sim.Tick);
    }

    [Fact]
    public void A_disposed_session_refuses_to_step_and_has_freed_its_sim()
    {
        var session = Session(1);
        var sim = session.Sim;

        session.Dispose();
        session.Dispose();

        Assert.Throws<ObjectDisposedException>(() => session.Step(1));
        Assert.Throws<ObjectDisposedException>(() => sim.Tick);
    }

    [Fact]
    public void A_session_refuses_negative_ticks()
    {
        using var empty = new SimSession(new Sim(1, Loaded, SimStart.Empty));

        Assert.Throws<ArgumentOutOfRangeException>(() => empty.Step(-1));
    }

    [Fact]
    public void A_session_refuses_no_sim() => Assert.Throws<ArgumentNullException>(() => new SimSession(null!));

    [Fact]
    public void A_component_channel_leaves_out_a_value_shared_from_the_prefab()
    {
        using var session = Session(3);

        var shared = session.Snapshot.Component<OwnPrefab>(); // every unit reads its prefab's, owning none
        session.Step(1);

        Assert.False(shared.Has(0));
        Assert.Equal(0, shared.Changed.Length);
    }

    [Fact]
    public void An_entity_born_and_gone_within_one_frame_gets_no_slot()
    {
        using var session = Session(3);
        var world = session.Sim.World;
        var born = world.CreateEntity(); // as if spawned in the frame's first ticks
        world.Set(born, new SimId(999));

        session.Snapshot.TakePrevious(); // before the frame's last tick
        world.Delete(born); // which it doesn't live through
        session.Snapshot.Build();

        Assert.Equal(3, session.Snapshot.Count);
        Assert.False(session.Snapshot.Slots.TryGetSlot(new SimId(999), out _));
    }

    [Fact]
    public void A_unit_that_loses_its_value_leaves_the_channel_in_its_change_list()
    {
        using var session = Session(3);
        var stamina = Stamina(session);
        var gone = Unit(session, session.Snapshot.IdOf(1));

        session.Sim.World.Delete(gone);
        session.Step(1);

        Assert.False(stamina.Has(1));
        Assert.Contains(1, stamina.Changed.ToArray());
        Assert.False(session.Snapshot.Templates.Has(1));
        Assert.True(stamina.Has(0) && stamina.Has(2));
    }

    [Fact]
    public void A_frame_that_runs_no_tick_empties_every_change_list_and_keeps_the_values()
    {
        using var session = Session();
        var stamina = Stamina(session);
        session.Step(1);
        Assert.NotEqual(0, stamina.Changed.Length);
        var (previous, current, time) = (stamina.Previous(0), stamina.Current(0), session.Snapshot.Time);

        session.Step(0);

        Assert.Equal(0, stamina.Changed.Length);
        Assert.Equal((previous, current, time), (stamina.Previous(0), stamina.Current(0), session.Snapshot.Time));
    }

    [Fact]
    public void A_value_lost_and_regained_within_a_frame_has_its_regained_value_as_its_previous()
    {
        using var session = Session(3);
        var stamina = Stamina(session);
        session.Step(1);
        var key = session.Sim.Content.KeyOf(Vital("stamina"));
        var unit = Unit(session, session.Snapshot.IdOf(1));
        var world = session.Sim.World;
        Assert.NotEqual(123, stamina.Previous(1));

        world.Remove<StatValue>(unit, key); // lost in the frame's first ticks
        session.Snapshot.TakePrevious(); // before its last tick, holding none
        world.Set(unit, key, new StatValue { Value = 123 }); // regained in that last tick
        session.Snapshot.Build();

        Assert.True(stamina.Has(1));
        Assert.Equal(123, stamina.Current(1));
        Assert.Equal(123, stamina.Previous(1)); // not the value it had two snapshots ago
    }

    // The entity of `id`, in the live sim.
    private static Entity Unit(SimSession session, SimId id)
    {
        using var query = session.Sim.World.Query().With<SimId>(Access.Read).Build();
        foreach (var chunk in query)
        {
            var ids = chunk.ReadField<SimId>(0);
            for (var i = 0; i < ids.Length; i++)
            {
                if (ids[i] == id)
                    return chunk.Entities[i];
            }
        }
        throw new InvalidOperationException($"No unit {id}.");
    }

    [Fact]
    public void Building_the_snapshot_after_a_step_allocates_nothing()
    {
        using var session = Session(1_000);
        Stamina(session); // its columns grown once, to every unit
        session.Snapshot.Stat(session.Sim.Content.KeyOf(Vital("calm")));
        session.Step(1);

        AllocationGuard.AssertNone(() => session.Step(1), times: 100);
        AllocationGuard.AssertNone(() => session.Step(3), times: 30);
    }

    private static int[] Slots(SimSession session, Func<SimId, bool> moved) =>
        ValueEnumerable
            .Range(0, session.Snapshot.Count)
            .Where(slot => moved(session.Snapshot.Slots.IdOf(slot)))
            .ToArray();

    private static SimId[] Ids(SimSession session) =>
        ValueEnumerable.Range(0, session.Snapshot.Count).Select(session.Snapshot.Slots.IdOf).ToArray();

    private static int[] Sorted(ReadOnlySpan<int> slots)
    {
        var sorted = slots.ToArray();
        Array.Sort(sorted);
        return sorted;
    }
}
