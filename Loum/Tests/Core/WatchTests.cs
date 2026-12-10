using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;
using Loum.Tests.Ecs;

namespace Loum.Tests.Core;

/// <summary>
/// A watcher (decision 406): after each tick's systems, read only, with no stream and no publishing, and in no save
/// or checksum, so a sim ticks alike with it or without it.
/// </summary>
public sealed class WatchTests
{
    private static readonly GameData Data = GameData
        .Load(
            [("beasts.yaml", Beasts.Text)],
            Loum.TestGame.LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        )
        .Data!; // !: the game's data has no error

    private static Sim New(int threads = 1)
    {
        var sim = new Sim(1, Data, Beasts.Start(Data), threads);
        Beasts.AddSystems(sim, Data);
        return sim;
    }

    // What a watcher saw of each tick: its number and the zone changes it read.
    private sealed class Counter(WatchSetup setup) : IWatcher
    {
        private readonly WatchReader<ZoneChanged> _changes = setup.Events<ZoneChanged>();

        public List<(long Tick, int Changes)> Seen { get; } = [];

        public void Watch(in Tick tick) => Seen.Add((tick.Number, _changes.Read().Length));
    }

    // A system reading the same events, before Loum's systems publish the tick's.
    private sealed class Reader(SystemSetup setup) : ISystem
    {
        private readonly EventReader<ZoneChanged> _changes = setup.Events<ZoneChanged>();

        public List<int> Seen { get; } = [];

        public void Run(in Tick tick) => Seen.Add(_changes.Read().Length);
    }

    // A watcher with a query of its own, built from its view (decision 417).
    private sealed class Querying(WatchSetup setup) : IWatcher
    {
        private readonly WorldView _view = setup.View; // taken in its factory: the setup refuses it after
        private readonly UnitIdsQuery _units = UnitIdsQuery.Build(setup.View);

        public long Rows { get; private set; }

        public void Watch(in Tick tick)
        {
            foreach (var chunk in _units.Chunks)
            {
                foreach (var id in chunk.SimId)
                {
                    if (_view.IsAlive(chunk.Entities[0]) && id.Value > 0)
                        Rows++;
                }
            }
        }
    }

    [Fact]
    public void A_watcher_reads_each_tick_after_its_systems_loums_among_them()
    {
        using var sim = new Sim(1, Data, Beasts.Start(Data), threads: 1);
        Reader? reader = null;
        sim.Add(setup => reader = new Reader(setup));
        Counter? counter = null;
        sim.Watch(setup => counter = new Counter(setup));

        for (var tick = 0; tick < 3; tick++)
            sim.Step();

        // Every cub's first zone is placed on tick 1: the watcher reads them that tick, a system the next.
        Assert.Equal(new long[] { 1, 2, 3 }, counter!.Seen.AsValueEnumerable().Select(static s => s.Tick).ToArray());
        Assert.Equal(
            reader!.Seen.AsValueEnumerable().Skip(1).ToArray(),
            counter.Seen.AsValueEnumerable().Take(2).Select(static s => s.Changes).ToArray()
        );
        Assert.True(counter.Seen[0].Changes > 0);
    }

    [Fact]
    public void A_sim_with_a_watcher_ticks_and_saves_as_one_without()
    {
        using var watched = New();
        using var alone = New();
        watched.Watch(setup => new Counter(setup));
        Querying? querying = null;
        watched.Watch(setup => querying = new Querying(setup));

        for (var tick = 0; tick < 50; tick++)
        {
            watched.Step();
            alone.Step();
            Assert.Equal(alone.Checksum(), watched.Checksum());
        }
        Assert.Equal(50 * 8, querying!.Rows); // it read every cub, every tick. !: Watch ran its factory
        var with = watched.DescribeSave();
        var without = alone.DescribeSave();
        Assert.Equal(without.Readers, with.Readers);
        Assert.Equal(without.Streams, with.Streams);
    }

    [Fact]
    public void A_watcher_reading_events_never_sorts_them()
    {
        using var watched = new Sim(1, Data, Beasts.Start(Data), threads: 1);
        using var alone = new Sim(1, Data, Beasts.Start(Data), threads: 1);
        Counter? counter = null;
        watched.Watch(setup => counter = new Counter(setup));

        for (var tick = 0; tick < 50; tick++)
        {
            watched.Step();
            alone.Step();
        }

        Assert.True(counter!.Seen.AsValueEnumerable().Sum(static s => s.Changes) > 0);
        Assert.Equal(alone.EventSorts.Scans, watched.EventSorts.Scans); // only Loum's own, for hooks aiming at something shared
        Assert.Equal(alone.EventSorts.Sorts, watched.EventSorts.Sorts);
    }

    // Each tick's zone changes, as published and as a system reads them.
    private sealed class BothOrders(WatchSetup setup) : IWatcher
    {
        private readonly WatchReader<ZoneChanged> _published = setup.Events<ZoneChanged>();
        private readonly WatchReader<ZoneChanged> _sorted = setup.Events<ZoneChanged>();

        public List<long> Published { get; } = [];

        public List<long> Sorted { get; } = [];

        public void Watch(in Tick tick)
        {
            foreach (var change in _published.Read())
                Published.Add(change.Unit.Value);
            foreach (var change in _sorted.ReadSorted())
                Sorted.Add(change.Unit.Value);
        }
    }

    // What a system reads of the zone changes, unit by unit.
    private sealed class Recorder(SystemSetup setup) : ISystem
    {
        private readonly EventReader<ZoneChanged> _changes = setup.Events<ZoneChanged>();

        public List<long> Seen { get; } = [];

        public void Run(in Tick tick)
        {
            foreach (var change in _changes.Read())
                Seen.Add(change.Unit.Value);
        }
    }

    [Fact]
    public void A_watcher_reads_sorted_from_a_copy_as_a_system_does_leaving_the_stream_as_published()
    {
        using var watched = new Sim(1, Data, Beasts.Start(Data), threads: 1);
        using var alone = new Sim(1, Data, Beasts.Start(Data), threads: 1);
        using var read = new Sim(1, Data, Beasts.Start(Data), threads: 1);
        Recorder? recorder = null;
        read.Add(setup => recorder = new Recorder(setup));
        foreach (var sim in (Sim[])[watched, alone, read])
        {
            sim.Step();
            sim.World.Delete(Unit(sim, 2)); // the last row moves into its place: rows out of SimId order
        }
        BothOrders? both = null;
        watched.Watch(setup => both = new BothOrders(setup));
        var before = 0;

        for (var tick = 0; tick < 300; tick++)
        {
            watched.Step();
            alone.Step();
            read.Step();
            if (tick == 0)
                before = recorder!.Seen.Count; // tick 1's, read in tick 2: before the watcher was there
        }
        read.Step(); // a system reads a tick's changes in the next

        Assert.NotEqual(both!.Sorted, both.Published); // rows out of order did publish out of order
        Assert.Equal(recorder!.Seen.AsValueEnumerable().Skip(before).ToArray(), both.Sorted.ToArray());
        Assert.Equal(alone.EventSorts.Scans, watched.EventSorts.Scans); // the copy's sorts count for nothing
    }

    private static Entity Unit(Sim sim, long id)
    {
        using var query = sim.World.Query().With<SimId>(Access.Read).Build();
        foreach (var chunk in query)
        {
            var ids = chunk.Field<SimId>(0);
            for (var i = 0; i < ids.Length; i++)
            {
                if (ids[i].Value == id)
                    return chunk.Entities[i];
            }
        }
        throw new InvalidOperationException($"No unit {id}.");
    }

    private sealed class Thrower : IWatcher
    {
        public void Watch(in Tick tick) => throw new InvalidOperationException("a watcher's own bug");
    }

    [Fact]
    public void A_watcher_that_throws_leaves_its_tick_whole()
    {
        using var sim = New();
        using var alone = New();
        sim.Watch(static _ => new Thrower());

        Assert.Throws<InvalidOperationException>(sim.Step);
        alone.Step();

        Assert.Equal(1, sim.Tick); // not faulted: it answers
        Assert.Equal(alone.Checksum(), sim.Checksum());
    }

    [Fact]
    public void A_sim_whose_watcher_threw_steps_again()
    {
        using var sim = New();
        using var alone = New();
        sim.Watch(static _ => new Thrower());
        Assert.Throws<InvalidOperationException>(sim.Step);
        alone.Step();

        Assert.Throws<InvalidOperationException>(sim.Step); // the watcher throwing again, after a whole tick
        alone.Step();

        Assert.Equal(2, sim.Tick);
        Assert.Equal(alone.Checksum(), sim.Checksum());
    }

#if LOUM_NAMES && LOUM_EXPLORER
    [Fact]
    public void A_watcher_that_throws_while_the_explorer_serves_leaves_the_next_tick_its_frame()
    {
        using var sim = New();
        sim.Watch(static _ => new Thrower());
        _ = Loum.Tests.Support.ExplorerHttp.Open(p => sim.ServeExplorer(p));

        Assert.Throws<InvalidOperationException>(sim.Step);
        var again = Assert.Throws<InvalidOperationException>(sim.Step); // its frame opened: the watcher threw again

        Assert.Equal("a watcher's own bug", again.Message);
        Assert.Equal(2, sim.Tick);
    }
#endif

    [Fact]
    public void A_watcher_is_added_at_any_tick_and_starts_from_there()
    {
        using var sim = New();
        sim.Step();
        sim.Step();
        Counter? counter = null;

        sim.Watch(setup => counter = new Counter(setup));
        sim.Step();

        Assert.Equal(3, Assert.Single(counter!.Seen).Tick);
    }

    [Fact]
    public void A_watchers_factory_returning_nothing_is_refused()
    {
        using var sim = New();

        Assert.Throws<InvalidOperationException>(() => sim.Watch<Counter>(static _ => null!));
    }

    [Fact]
    public void A_watcher_cant_step_the_sim_it_watches()
    {
        using var sim = New();
        sim.Watch(_ => new Stepper(sim));

        Assert.Throws<InvalidOperationException>(sim.Step);
        Assert.Equal(1, sim.Tick);
    }

    private sealed class Stepper(Sim sim) : IWatcher
    {
        public void Watch(in Tick tick) => sim.Step();
    }

    // ---------- a setup's lifetime (decision 417)

    // A system that would also watch: as a system, it was given the whole world.
    private sealed class Both(SystemSetup setup) : ISystem, IWatcher
    {
        public void Run(in Tick tick) { }

        public void Watch(in Tick tick) => _ = setup.World;
    }

    [Fact]
    public void A_system_is_refused_as_a_watcher()
    {
        using var sim = New();
        Both? both = null;
        sim.Add(setup => both = new Both(setup));

        Assert.Throws<InvalidOperationException>(() => sim.Watch(_ => both!)); // !: Add ran its factory
    }

    // A watcher handed a system's setup, leaked from its factory.
    private sealed class Leaked(SystemSetup setup) : IWatcher
    {
        public void Watch(in Tick tick) => _ = setup.World;
    }

    private sealed class Holder(SystemSetup setup) : ISystem
    {
        public SystemSetup Setup { get; } = setup;

        public void Run(in Tick tick) { }
    }

    [Fact]
    public void A_systems_setup_leaked_to_a_watcher_reaches_the_world_no_more()
    {
        using var sim = New();
        Holder? holder = null;
        sim.Add(setup => holder = new Holder(setup));
        sim.Watch(_ => new Leaked(holder!.Setup)); // !: Add ran its factory

        var refused = Assert.Throws<InvalidOperationException>(sim.Step);

        Assert.Contains("SystemSetup", refused.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => holder!.Setup.Events<ZoneChanged>());
    }

    // A watcher keeping its setup, and its view, past its factory.
    private sealed class Keeper(WatchSetup setup) : IWatcher
    {
        private readonly WorldView _view = setup.View;

        public bool Building { get; init; }

        public void Watch(in Tick tick)
        {
            if (Building)
                _ = UnitIdsQuery.Build(_view); // one more query a tick, every new table matched to it
            else
                _ = setup.View;
        }
    }

    [Theory]
    [InlineData(false, "WatchSetup")]
    [InlineData(true, "factory")]
    public void A_watchers_setup_and_view_build_nothing_after_its_factory(bool building, string said)
    {
        using var sim = New();
        sim.Watch(setup => new Keeper(setup) { Building = building });

        var refused = Assert.Throws<InvalidOperationException>(sim.Step);

        Assert.Contains(said, refused.Message, StringComparison.Ordinal);
    }

    // ---------- a World a system's factory took, handed to a watcher on purpose (CSharpRules D3, #90)

    // A watcher given a World, building its query from it in its factory or in its Watch.
    private sealed class Handed(World world, bool late) : IWatcher
    {
        private readonly UnitIdsQuery? _units = late ? null : UnitIdsQuery.Build(world);

        public void Watch(in Tick tick) => _ = _units ?? UnitIdsQuery.Build(world);
    }

    // A watcher given a query a system's factory built from the world, one that writes.
    private sealed class HandedQuery(Query query) : IWatcher
    {
        public void Watch(in Tick tick)
        {
            foreach (var chunk in query)
                chunk.Field<SimId>(0)[0] = new SimId(-1);
        }
    }

    // A watcher given a system's query, freeing it.
    private sealed class Freeing(Query query) : IWatcher
    {
        public void Watch(in Tick tick) => query.Dispose();
    }

    // A watcher given a builder of the world's query, building it as it watches.
    private sealed class BuilderWatcher(QueryBuilder builder, bool transient) : IWatcher
    {
        public void Watch(in Tick tick) => _ = transient ? builder.BuildTransient() : builder.Build();
    }

    // A system's factory taking the world, as Add hands it, for a watcher.
    private static World TakeWorld(Sim sim)
    {
        World? world = null;
        sim.Add(setup =>
        {
            world = setup.World;
            return new Holder(setup);
        });
        return world!; // !: Add ran its factory
    }

    // A system's factory building a query of the world that writes, for a watcher.
    private static Query HoldQuery(Sim sim)
    {
        Query? units = null;
        sim.Add(setup =>
        {
            units = setup.World.Query().With<SimId>(Access.ReadWrite).Build();
            return new Holder(setup);
        });
        return units!; // !: Add ran its factory
    }

    [Fact]
    public void A_world_handed_to_a_watchers_factory_builds_no_query()
    {
        using var sim = New();
        var world = TakeWorld(sim);

        var refused = Assert.Throws<InvalidOperationException>(() => sim.Watch(_ => new Handed(world, late: false)));

        Assert.Contains("WorldView", refused.Message, StringComparison.Ordinal);
        sim.Step(); // the time of watchers is over: the systems' queries loop
        Assert.Equal(1, sim.Tick);
    }

    [Fact]
    public void A_world_handed_to_a_watcher_builds_no_query_as_it_watches()
    {
        using var sim = New();
        var world = TakeWorld(sim);
        sim.Watch(_ => new Handed(world, late: true));

        var refused = Assert.Throws<InvalidOperationException>(sim.Step);

        Assert.Contains("WorldView", refused.Message, StringComparison.Ordinal);
        Assert.Equal(1, sim.Tick); // not faulted: it answers
        Assert.NotEqual(Entity.None, Unit(sim, 1)); // a watcher that threw leaves the world's queries looping
    }

    [Fact]
    public void A_query_of_the_world_handed_to_a_watcher_loops_over_nothing()
    {
        using var sim = New();
        using var alone = New();
        var units = HoldQuery(sim);
        _ = HoldQuery(alone); // the same systems, with no watcher
        sim.Watch(_ => new HandedQuery(units));

        var refused = Assert.Throws<InvalidOperationException>(sim.Step);
        alone.Step();

        Assert.Contains("WorldView", refused.Message, StringComparison.Ordinal);
        Assert.Equal(alone.Checksum(), sim.Checksum()); // nothing written
        Assert.NotEqual(Entity.None, Unit(sim, 1)); // between two ticks, a query of the world loops again
    }

    [Fact]
    public void A_query_of_the_world_handed_to_a_watcher_isnt_freed_by_it()
    {
        using var sim = New();
        var units = HoldQuery(sim);
        sim.Watch(_ => new Freeing(units));

        var refused = Assert.Throws<InvalidOperationException>(sim.Step);

        Assert.Contains("WorldView", refused.Message, StringComparison.Ordinal);
        Assert.True(units.Count() > 0); // still the system's, not freed
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_builder_of_the_world_handed_to_a_watcher_builds_nothing(bool transient)
    {
        using var sim = New();
        QueryBuilder? builder = null;
        sim.Add(setup =>
        {
            builder = setup.World.Query().With<SimId>(Access.ReadWrite);
            return new Holder(setup);
        });
        sim.Watch(_ => new BuilderWatcher(builder!, transient)); // !: Add ran its factory

        var refused = Assert.Throws<InvalidOperationException>(sim.Step);

        Assert.Contains("WorldView", refused.Message, StringComparison.Ordinal);
        using var built = transient ? builder!.BuildTransient() : builder!.Build(); // between two ticks, it builds
        Assert.True(built.Count() > 0);
    }

    [Fact]
    public void A_watchers_kept_view_still_tells_what_is_alive()
    {
        using var sim = New();
        WorldView? view = null;
        sim.Watch(setup =>
        {
            view = setup.View;
            return new Counter(setup);
        });
        var unit = sim.World.CreateEntity();

        Assert.True(view!.IsAlive(unit)); // !: Watch ran its factory
    }

    // ---------- a reference that died (decision 410)

    [Fact]
    public void A_game_asks_whether_a_reference_it_kept_is_alive()
    {
        using var sim = New();
        var mate = sim.World.CreateEntity();

        Assert.True(sim.World.IsAlive(mate));
        sim.World.Delete(mate);

        Assert.False(mate.IsNone); // nothing clears a handle kept in a field
        Assert.False(sim.World.IsAlive(mate));
        Assert.False(sim.World.IsAlive(Entity.None));
    }
}
