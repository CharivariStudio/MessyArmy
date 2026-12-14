using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Presentation;
using Loum.TestGame;
using Loum.Tests.Authoring;
using Loum.Tests.Core;
using Loum.Tests.Support;

namespace Loum.Tests.Presentation;

/// <summary>
/// The snapshot handed between two threads (decision 517 as amended, mode B's first step, #401): the sim's side
/// publishes after each tick into one of three buffers, the presenter's takes the newest at each frame. Driven by hand
/// from one thread, the race forced by a hook, and from two for the allocations; a Messy game runs the two-thread
/// stress test (Messy.Tests' <c>SnapshotBuffersTests</c>).
/// </summary>
[Collection(AllocationGuardCollection.Name)]
public sealed class SnapshotBuffersTests
{
    // 20 ticks a second: stamina loses 3 every 20 ticks, each unit on its own phase (StatsTests); calm never moves.
    private const string Data = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: {} }
        factions:
          types:
            orc: { is: brute, traits: {} }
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

    private static readonly GameData Jobs = LoadJobs();

    private static GameData LoadJobs()
    {
        var load = GameData.Load(
            [("beasts.yaml", AssigningTests.Text)],
            Loum.TestGame.LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        return load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
    }

    private static Entity Vital(SimSession session, string key)
    {
        foreach (var (vital, _) in Loaded.Entries<UnitEntry>()[0].Traits.Keyed<VitalData>())
        {
            if (Loaded.Key(vital) == key)
                return session.Sim.Content.KeyOf(vital);
        }
        throw new InvalidOperationException($"The walker has no vital {key}.");
    }

    private static SimSession Walkers(int walkers = 40) =>
        new(new Sim(1, Loaded, SimStart.Empty.Spawn(Loaded.Find<UnitEntry>("walker"), walkers)));

    // A session of walkers in mode B, its stamina channel made and stepped once in mode A first.
    private static (SimSession Session, Channel<int> Stamina) Buffered(int walkers = 40)
    {
        var session = Walkers(walkers);
        var stamina = session.Snapshot.Stat(Vital(session, "stamina"));
        session.Step(1);
        session.Snapshot.StartBuffers();
        return (session, stamina);
    }

    // Diggers 1 to 3, then an idler, in mode B from the start.
    private static SimSession Diggers()
    {
        var sim = new Sim(
            1,
            Jobs,
            SimStart.Empty.Spawn(Jobs.Find<BeastEntry>("digger"), 3).Spawn(Jobs.Find<BeastEntry>("idler"), 1),
            threads: 1
        );
        sim.Add(static setup => new Digging(setup));
        sim.Add(static setup => new Resting(setup));
        var session = new SimSession(sim);
        session.Snapshot.StartBuffers();
        return session;
    }

    private static SimId Id(long value) => new(value);

    // Each walker's stamina in the live sim, by SimId: what a buffer must have copied.
    private static Dictionary<SimId, int> Live(SimSession session)
    {
        var sim = session.Sim;
        var key = Vital(session, "stamina");
        var values = new Dictionary<SimId, int>();
        using var query = sim.World.Query().With<SimId>(Access.Read).With<StatValue>(key, Access.Read).Build();
        foreach (var chunk in query)
        {
            foreach (var unit in chunk.Entities)
                values.Add(sim.World.Get<SimId>(unit), sim.World.GetStat(unit, key).Value);
        }
        return values;
    }

    private static int[] Sorted(ReadOnlySpan<int> slots)
    {
        var sorted = slots.ToArray();
        Array.Sort(sorted);
        return sorted;
    }

    [Fact]
    public void Starting_mode_B_leaves_the_frame_reading_what_it_read()
    {
        using var session = Walkers();
        var stamina = session.Snapshot.Stat(Vital(session, "stamina"));
        session.Step(1);
        var snapshot = session.Snapshot;
        var before = (
            snapshot.Count,
            snapshot.IdOf(7),
            stamina.Previous(7),
            stamina.Current(7),
            string.Join(",", Sorted(stamina.Changed)),
            snapshot.Time
        );

        snapshot.StartBuffers();

        Assert.True(snapshot.Buffered);
        Assert.Equal(
            before,
            (
                snapshot.Count,
                snapshot.IdOf(7),
                stamina.Previous(7),
                stamina.Current(7),
                string.Join(",", Sorted(stamina.Changed)),
                snapshot.Time
            )
        );
    }

    [Fact]
    public void Two_ticks_published_before_one_take_give_the_last_two_ticks_values_and_both_ticks_changes()
    {
        var (session, stamina) = Buffered();
        using var owned = session;
        var start = Live(session);
        session.PublishTick(0);
        var between = Live(session);
        session.PublishTick(0);
        var last = Live(session);

        Assert.True(session.Snapshot.Take());

        var snapshot = session.Snapshot;
        var changed = new List<int>();
        for (var slot = 0; slot < snapshot.Count; slot++)
        {
            var id = snapshot.IdOf(slot);
            Assert.Equal(between[id], stamina.Previous(slot));
            Assert.Equal(last[id], stamina.Current(slot));
            if (start[id] != between[id] || between[id] != last[id])
                changed.Add(slot);
        }
        Assert.NotEmpty(changed);
        Assert.Equal(changed, Sorted(stamina.Changed)); // each tick's, each slot once
        Assert.Equal(TimeSpan.FromMilliseconds(150), snapshot.Time.Elapsed); // tick 3
    }

    [Fact]
    public void A_take_with_nothing_new_empties_the_change_lists_and_keeps_the_values()
    {
        var (session, stamina) = Buffered();
        using var owned = session;
        session.PublishTick(0);
        session.Snapshot.Take();
        Assert.NotEqual(0, stamina.Changed.Length);
        var before = (stamina.Previous(0), stamina.Current(0), session.Snapshot.Time);

        Assert.False(session.Snapshot.Take());

        Assert.Equal(0, stamina.Changed.Length);
        Assert.Equal(before, (stamina.Previous(0), stamina.Current(0), session.Snapshot.Time));
    }

    [Fact]
    public void Ticks_published_while_the_presenter_reads_its_frame_leave_that_frame_as_it_was()
    {
        var (session, stamina) = Buffered();
        using var owned = session;
        session.PublishTick(0);
        session.Snapshot.Take();
        var frame = new int[session.Snapshot.Count];
        for (var slot = 0; slot < frame.Length; slot++)
            frame[slot] = stamina.Current(slot);
        var (time, changed) = (session.Snapshot.Time, string.Join(",", Sorted(stamina.Changed)));

        for (var tick = 0; tick < 60; tick++)
            session.PublishTick(0); // every other buffer written many times over

        for (var slot = 0; slot < frame.Length; slot++)
            Assert.Equal(frame[slot], stamina.Current(slot));
        Assert.Equal((time, changed), (session.Snapshot.Time, string.Join(",", Sorted(stamina.Changed))));
        Assert.True(session.Snapshot.Take());
        Assert.Equal(TimeSpan.FromMilliseconds(50 * 62), session.Snapshot.Time.Elapsed); // the newest
    }

    [Fact]
    public void A_buffer_taken_between_its_fill_and_its_handover_has_what_it_carries_again_dropped_at_the_next_take()
    {
        using var session = Diggers();
        var snapshot = session.Snapshot;
        var task = snapshot.Jobs(1);
        session.Send(new AssignDigger(Id(1), Id(3)));
        session.PublishTick(0); // the job started, in a buffer not taken yet
        var raced = (Started: -1, Changed: -1);
        snapshot.Writer.Filled = () =>
        {
            snapshot.Writer.Filled = null;
            Assert.True(snapshot.Take()); // the last buffer, taken as the next is filled with its moment carried
            raced = (snapshot.JobsStarted.Length, task.Changed.Length);
        };

        session.PublishTick(0); // nothing new in this tick
        Assert.True(snapshot.Take());

        Assert.Equal((1, 1), raced);
        Assert.Equal(0, snapshot.JobsStarted.Length); // carried again, stamped with a tick already taken: dropped
        Assert.Equal(0, task.Changed.Length);
        Assert.True(task.Has(snapshot.SlotOf(Id(1))));
    }

    [Fact]
    public void A_buffer_never_taken_has_its_moments_carried_into_the_next_in_order()
    {
        using var session = Diggers();
        var snapshot = session.Snapshot;
        var dig = session.Looks.JobKind(new EntryKey<JobEntry>("dig"));
        session.Send(new AssignDigger(Id(1), Id(3)));
        session.PublishTick(0);
        session.Send(new Unassign(Id(1)));
        var refused = session.Send(new Unassign(Id(2))); // no job: refused
        session.PublishTick(0);
        session.Send(new AssignDigger(Id(1), Id(2)));
        session.PublishTick(0);

        Assert.True(snapshot.Take());

        var (one, two, three) = (snapshot.SlotOf(Id(1)), snapshot.SlotOf(Id(2)), snapshot.SlotOf(Id(3)));
        Assert.Equal(
            [new JobMoment(one, dig, three, JobHow.Started, 1), new JobMoment(one, dig, two, JobHow.Started, 1)],
            snapshot.JobsStarted.ToArray()
        );
        Assert.Equal([new JobMoment(one, dig, three, JobHow.Cancelled, 1)], snapshot.JobsEnded.ToArray());
        Assert.Equal([refused], snapshot.Rejections.ToArray().AsValueEnumerable().Select(r => r.Sequence).ToArray());
        Assert.True(snapshot.Rejected(refused, out UnassignRefusal why));
        Assert.Equal(UnassignRefusal.NoJob, why);
        Assert.Equal([one], snapshot.Jobs(1).Changed.ToArray());
    }

    [Fact]
    public void A_buffer_carries_when_its_tick_was_due_and_the_last_command_the_sim_took()
    {
        using var session = Diggers();
        var snapshot = session.Snapshot;
        session.PublishTick(1_000);
        snapshot.Take();
        var before = (snapshot.Due, snapshot.Sequence);
        session.Send(new AssignDigger(Id(1), Id(3)));
        session.Send(new AssignDigger(Id(2), Id(3)));

        session.PublishTick(2_000);
        snapshot.Take();

        Assert.Equal((1_000L, 0L), before);
        Assert.Equal((2_000L, 2L), (snapshot.Due, snapshot.Sequence));
    }

    [Fact]
    public void A_channel_asked_for_in_mode_B_comes_empty_and_fills_from_the_next_buffer_every_entity_in_its_changes()
    {
        var (session, _) = Buffered();
        using var owned = session;
        var snapshot = session.Snapshot;

        var calm = snapshot.Stat(Vital(session, "calm"));
        var empty = (calm.Has(0), calm.Changed.Length);
        snapshot.Take(); // nothing new yet: still empty
        var stillEmpty = (calm.Has(0), calm.Changed.Length);
        session.PublishTick(0);
        snapshot.Take();

        Assert.Equal((false, 0), empty);
        Assert.Equal((false, 0), stillEmpty);
        Assert.Equal(40, calm.Changed.Length);
        Assert.Equal(50, calm.Current(0));
        Assert.Equal(50, calm.Previous(0));
    }

    [Fact]
    public void The_traits_asked_for_in_mode_B_fill_from_the_next_buffer()
    {
        using var session = Diggers();
        var snapshot = session.Snapshot;

        var traits = snapshot.Traits;
        var strong = traits.Of(new EntryKey<TraitEntry>("strong"));
        var digger = snapshot.SlotOf(Id(1));
        var before = traits.Has(digger, strong);
        session.PublishTick(0);
        snapshot.Take();

        Assert.False(before);
        Assert.True(traits.Has(digger, strong));
        Assert.False(traits.Has(snapshot.SlotOf(Id(4)), strong)); // the idler
        Assert.Equal(4, traits.Changed.Length);
    }

    [Fact]
    public void An_entity_made_and_removed_between_two_frames_has_a_slot_holding_no_value_and_slots_keep_their_ids()
    {
        var (session, stamina) = Buffered(3);
        using var owned = session;
        var snapshot = session.Snapshot;
        var ids = new[] { snapshot.IdOf(0), snapshot.IdOf(1), snapshot.IdOf(2) };
        var world = session.Sim.World;
        var born = world.CreateEntity();
        world.Set(born, new SimId(999));

        session.PublishTick(0); // the sim's side sees it
        world.Delete(born);
        session.PublishTick(0); // and sees it gone
        snapshot.Take();

        Assert.Equal(4, snapshot.Count);
        Assert.Equal(new SimId(999), snapshot.IdOf(3));
        Assert.Equal(3, snapshot.SlotOf(new SimId(999)));
        Assert.False(snapshot.Templates.Has(3));
        Assert.False(stamina.Has(3));
        Assert.Equal(ids, new[] { snapshot.IdOf(0), snapshot.IdOf(1), snapshot.IdOf(2) });
    }

    [Fact]
    public void Mode_A_s_steps_are_refused_once_mode_B_has_started()
    {
        var (session, _) = Buffered();
        using var owned = session;

        Assert.Throws<InvalidOperationException>(() => session.Step(0));
        Assert.Throws<InvalidOperationException>(() => session.Step(1));
        Assert.Throws<InvalidOperationException>(() => session.Snapshot.StartBuffers());
        Assert.Equal(1, session.Sim.Tick); // refused before a tick ran
    }

    [Fact]
    public void A_tick_is_published_once_and_only_in_mode_B()
    {
        using var plain = Walkers(1);
        var (session, _) = Buffered(1);
        using var owned = session;
        session.PublishTick(0);

        Assert.Throws<InvalidOperationException>(() => session.Snapshot.Publish(0));
        Assert.Throws<InvalidOperationException>(() => plain.PublishTick(0));
        Assert.Throws<InvalidOperationException>(() => plain.Snapshot.Publish(0));
        Assert.Throws<InvalidOperationException>(() => plain.Snapshot.Take());
        Assert.Equal(0, plain.Sim.Tick); // refused before a tick ran
    }

    [Fact]
    public void A_channel_mode_B_can_t_make_is_refused_at_the_next_take_and_the_channels_after_it_keep_their_values()
    {
        var (session, _) = Buffered();
        using var owned = session;
        var snapshot = session.Snapshot;

        var none = snapshot.Component<UnitJob>(); // not a component: no query reads it
        var calm = snapshot.Stat(Vital(session, "calm"));
        session.PublishTick(0);
        var refused = Assert.Throws<InvalidOperationException>(() => snapshot.Take());
        session.PublishTick(0);
        var next = snapshot.Take(); // refused once

        Assert.Contains("UnitJob", refused.Message, StringComparison.Ordinal);
        Assert.True(next);
        Assert.False(none.Has(0));
        Assert.Equal(50, calm.Current(0)); // its own column, not the refused one's
    }

    [Fact]
    public void Publishing_a_tick_and_taking_a_frame_allocate_nothing_each_on_its_own_thread()
    {
        var (session, stamina) = Buffered(1_000);
        using var owned = session;
        session.Snapshot.Stat(Vital(session, "calm"));
        var sim = session.Sim;
        var go = new ManualResetEventSlim();
        var done = 0;
        var simBytes = 0L;
        Exception? failed = null;
        var simThread = new Thread(() =>
        {
            try
            {
                sim.MoveToCurrentThread();
                for (var tick = 0; tick < 50; tick++)
                    session.PublishTick(0); // every buffer grown, the presenter taking meanwhile
                Volatile.Write(ref done, 1);
                go.Wait();
                var before = Allocations.ManagedBytes;
                for (var tick = 0; tick < 200; tick++)
                    session.PublishTick(0);
                simBytes = Allocations.ManagedBytes - before;
            }
            catch (Exception e)
            {
                failed = e;
            }
            finally
            {
                Volatile.Write(ref done, 2);
            }
        });
        simThread.IsBackground = true; // never keeps the test host alive
        simThread.Start();
        var (flecs, own) = (0L, 0L);
        var presenterBytes = 0L;
        var taken = 0;
        try
        {
            while (Volatile.Read(ref done) == 0)
                session.Snapshot.Take(); // the warm-up, alongside
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect(); // as Allocated.By: no background collection ends in the window
            (flecs, own) = (Allocations.Flecs, Allocations.OwnNative);
            var presenterBefore = Allocations.ManagedBytes;
            go.Set();
            var takes = 0;
            while (Volatile.Read(ref done) == 1)
            {
                takes++;
                if (session.Snapshot.Take())
                    taken++;
                _ = stamina.Current(takes % 1_000);
            }
            presenterBytes = Allocations.ManagedBytes - presenterBefore;
        }
        finally
        {
            go.Set(); // a failure here leaves the sim's thread no wait to hang in
            simThread.Join();
            sim.MoveToCurrentThread(); // back, to be disposed here
        }
        var native = (Allocations.Flecs - flecs, Allocations.OwnNative - own);

        Assert.Null(failed);
        Assert.True(taken > 0, "the presenter took no buffer while the sim published");
        Assert.Equal((0L, 0L, 0L, 0L), (simBytes, presenterBytes, native.Item1, native.Item2));
    }
}
