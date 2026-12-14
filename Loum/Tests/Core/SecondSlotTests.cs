using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;
using Loum.TestSupport;

namespace Loum.Tests.Core;

/// <summary>
/// The SpawnSystem's second slot (decision 512): a system's pass asks it for spawns, removals and changes, applied
/// after the game's systems and before Loum's own passes, in id order, those of one id in the order they were asked, as
/// the first slot applies a handler's; nothing waits across a save.
/// </summary>
public sealed class SecondSlotTests
{
    private static readonly GameData Data = Load();

    private const int After = 30; // ticks a load runs beside its original

    private static GameData Load() =>
        GameData
            .Load(
                [("beasts.yaml", Beasts.Text)],
                TestSims.TestGame, // with this assembly's command kinds, which a save logs (decision 414)
                Path.Combine(Path.GetTempPath(), "loum-no-assets")
            )
            .Data!; // !: the game's data has no error

    internal enum How
    {
        AddPace, // a [State] none of the beasts' templates gives, with its value
        AddAsleep, // a [Tag] none of them gives
        RemovePace,
        RemoveAsleep,
        Spawn, // a cub, its id the next
        Despawn,
        DespawnAsked, // DespawnAsked's answer kept
    }

    // An ask of the SpawnSystem for `Id`, `Value` a Pace's.
    [ConsoleHidden]
    internal readonly record struct Ask(long Id, How How, int Value = 0);

    // What `Ask` says, asked of `spawning`; a refusal kept in `refused`, a spawn's id in `spawned`, DespawnAsked's answer
    // in `asked`.
    private static void Run(SpawnSystem spawning, Ask ask, List<string> refused, List<SimId> spawned, List<bool> asked)
    {
        var id = new SimId(ask.Id);
        try
        {
            switch (ask.How)
            {
                case How.AddPace:
                    spawning.Add(id, new Pace { Santé = ask.Value });
                    break;
                case How.AddAsleep:
                    spawning.Add<Asleep>(id);
                    break;
                case How.RemovePace:
                    spawning.Remove<Pace>(id);
                    break;
                case How.RemoveAsleep:
                    spawning.Remove<Asleep>(id);
                    break;
                case How.Spawn:
                    spawned.Add(spawning.Spawn(Data.Find<BeastEntry>("cub")));
                    break;
                case How.Despawn:
                    spawning.Despawn(id);
                    break;
                default:
                    asked.Add(spawning.DespawnAsked(id));
                    break;
            }
        }
        catch (InvalidOperationException refusal)
        {
            refused.Add(refusal.Message);
        }
    }

    // Asks in a command's handler what its command says, and in its pass what a test set for its next pass: both slots.
    private sealed class Asker : ISystem, ICommandHandler<Ask>
    {
        private readonly SpawnSystem _spawning;

        public Asker(SystemSetup setup)
        {
            _spawning = setup.SpawnSystem();
            setup.Handle(this);
        }

        // What its next pass asks, cleared once asked.
        public List<Ask> Next { get; } = [];

        public List<string> Refused { get; } = [];

        public List<SimId> Spawned { get; } = [];

        public List<bool> Asked { get; } = [];

        public void Handle(in Tick tick, in Command<Ask> command) =>
            SecondSlotTests.Run(_spawning, command.Value, Refused, Spawned, Asked);

        public void Run(in Tick tick)
        {
            foreach (var ask in Next)
                SecondSlotTests.Run(_spawning, ask, Refused, Spawned, Asked);
            Next.Clear();
        }
    }

    // Reads, in its pass, what the watched units hold: the system right after the asker.
    private sealed class Reader(SystemSetup setup) : ISystem
    {
        private readonly World _world = setup.World;

        public List<(long Id, bool Alive, int? Santé, bool Asleep)> Seen { get; } = [];

        public long[] Watched { get; set; } = [];

        public void Run(in Tick tick)
        {
            foreach (var id in Watched)
            {
                var entity = Of(_world, id);
                Seen.Add(
                    entity.IsNone
                        ? (id, false, null, false)
                        : (
                            id,
                            true,
                            _world.Has<Pace>(entity) ? _world.Get<Pace>(entity).Santé : null,
                            _world.Has<Asleep>(entity)
                        )
                );
            }
        }
    }

    // The test game with the asker first and the reader after it, at that many threads, split from 2 rows a worker.
    private static Sim New(out Asker asker, out Reader reader, int threads = 1)
    {
        var sim = SimColumns.NewSplit(1, Data, Beasts.Start(Data), threads, rowsPerWorker: 2);
        Asker? made = null;
        Reader? read = null;
        sim.Add(setup => made = new Asker(setup));
        sim.Add(setup => read = new Reader(setup));
        Beasts.AddSystems(sim, Data);
        (asker, reader) = (made!, read!); // !: Add ran the factories
        return sim;
    }

    [Fact]
    public void What_a_pass_asks_is_applied_after_the_systems_on_its_tick()
    {
        using var sim = New(out var asker, out var reader);
        sim.Step();
        reader.Watched = [2, 3, 5, 9];

        asker.Next.AddRange([new(3, How.AddPace, 5), new(5, How.AddAsleep), new(0, How.Spawn), new(2, How.Despawn)]);
        sim.Step();
        var (seen, ids, holders) = (reader.Seen.ToArray(), Ids(sim), Holders(sim));
        reader.Seen.Clear();
        sim.Step();

        Assert.Empty(asker.Refused);
        Assert.Equal([new SimId(9)], asker.Spawned); // the next id, given when asked
        // The system after the asker saw the tick as the first slot left it: the second applies after every system,
        // before the tick ends.
        Assert.Equal(
            [(2L, true, null, false), (3L, true, null, false), (5L, true, null, false), (9L, false, null, false)],
            seen
        );
        Assert.Equal([1L, 3, 4, 5, 6, 7, 8, 9], ids);
        Assert.Equal([(3L, 5, false), (5L, null, true)], holders);
        Assert.Equal(
            [(2L, false, null, false), (3L, true, 5, false), (5L, true, null, true), (9L, true, null, false)],
            reader.Seen
        );
    }

    [Fact]
    public void A_passs_changes_are_applied_in_id_order_whatever_order_they_were_asked_in()
    {
        // Two units moved into Pace's table on one tick: the rows land there in the order the changes are applied, which
        // is the ids', not the pass's.
        using var asked = New(out var first, out _);
        using var reversed = New(out var second, out _);
        asked.Step();
        reversed.Step();

        first.Next.AddRange([new(2, How.AddPace, 1), new(7, How.AddPace, 1), new(5, How.AddPace, 1)]);
        second.Next.AddRange([new(7, How.AddPace, 1), new(5, How.AddPace, 1), new(2, How.AddPace, 1)]);
        asked.Step();
        reversed.Step();

        Assert.Equal([2L, 5, 7], RowsHolding(asked));
        Assert.Equal([2L, 5, 7], RowsHolding(reversed));
        Assert.Equal(asked.Checksum(), reversed.Checksum());
    }

    [Fact]
    public void Of_a_passs_asks_of_one_id_the_last_asked_is_what_it_holds()
    {
        using var sim = New(out var asker, out _);
        sim.Step();

        asker.Next.AddRange([
            new(1, How.AddPace, 1),
            new(1, How.AddPace, 2), // its value replaced
            new(2, How.AddAsleep),
            new(2, How.RemoveAsleep), // added, then taken off
            new(3, How.RemoveAsleep), // none held: nothing done
            new(3, How.AddAsleep), // then added
        ]);
        sim.Step();

        Assert.Empty(asker.Refused);
        Assert.Equal([(1L, 2, false), (3L, null, true)], Holders(sim));
    }

    [Fact]
    public void A_cub_spawned_in_a_pass_has_its_stats_computed_on_that_tick_as_a_starting_cubs_are()
    {
        // Loum's passes come after the second slot: the stats system computes it on the tick it was asked.
        var calm = Data.Stat(new StatKey("calm", "value"));
        using var started = new Sim(1, Data, Beasts.Start(Data), threads: 1);
        started.Step();
        var expected = started.World.Get<StatValue>(Of(started.World, 1), started.Content.KeyOf(calm)).Value;
        using var sim = New(out var asker, out _);
        for (var i = 0; i < 5; i++)
            sim.Step();

        asker.Next.Add(new(0, How.Spawn));
        sim.Step();

        var cub = Of(sim.World, 9);
        Assert.False(sim.World.Get<StatsDirty>(cub).Value);
        Assert.Equal(expected, sim.World.Get<StatValue>(cub, sim.Content.KeyOf(calm)).Value);
    }

    [Fact]
    public void A_pass_meets_what_the_first_slot_made_and_changed_and_not_what_it_removed()
    {
        // Decision 507's rules across the two slots: the pass asks of the world the first slot left. The cub the handler
        // spawned is alive, its changes and removal the pass's to ask; the unit it removed is neither alive nor asked
        // for, so a second removal, or a change, is refused as one of an id never given.
        using var sim = New(out var asker, out _);
        sim.Step();

        sim.Send(0, new Ask(0, How.Spawn)); // 9
        sim.Send(0, new Ask(4, How.AddPace, 3));
        sim.Send(0, new Ask(3, How.Despawn));
        asker.Next.AddRange([
            new(9, How.AddAsleep),
            new(4, How.RemovePace),
            new(4, How.AddAsleep),
            new(3, How.DespawnAsked),
            new(3, How.Despawn),
            new(3, How.AddAsleep),
        ]);
        sim.Step();

        Assert.Equal(
            [
                "No entity alive or asked for has id 3: only one is removed (decision 507).",
                "No entity alive or asked for has id 3: a component is added to or removed from one (decision 510).",
            ],
            asker.Refused
        );
        Assert.Equal([false], asker.Asked); // removed at the first slot: no longer asked
        Assert.Equal([(4L, null, true), (9L, null, true)], Holders(sim));
        Assert.Equal([1L, 2, 4, 5, 6, 7, 8, 9], Ids(sim));
    }

    [Fact]
    public void Within_the_passes_a_removal_asked_twice_or_a_change_after_it_is_refused_and_a_spawn_can_be_removed()
    {
        using var sim = New(out var asker, out var reader);
        sim.Step();
        reader.Watched = [4];

        asker.Next.AddRange([
            new(4, How.AddPace, 2), // before its removal: applied, then the unit removed
            new(4, How.Despawn),
            new(4, How.DespawnAsked),
            new(4, How.Despawn),
            new(4, How.AddAsleep),
            new(0, How.Spawn), // 9: made and removed at the slot
            new(9, How.AddAsleep),
            new(9, How.Despawn),
        ]);
        sim.Step();
        sim.Send(0, new Ask(0, How.Spawn));
        sim.Step();

        Assert.Equal(
            [
                "The removal of 4 is asked already this tick: ask once (decision 507).",
                "The removal of 4 is asked already this tick: nothing is added to it nor removed from it after (decision 510). Ask DespawnAsked first.",
            ],
            asker.Refused
        );
        Assert.Equal([true], asker.Asked);
        Assert.Equal((4L, true, null, false), reader.Seen[0]); // still standing for the passes after the asker
        Assert.Equal([new SimId(9), new SimId(10)], asker.Spawned); // 9's id never given again
        Assert.Equal([1L, 2, 3, 5, 6, 7, 8, 10], Ids(sim));
        Assert.Empty(Holders(sim));
    }

    // A grant given in a pass and in a handler (decision 511): the trait, its modifiers and the `while` reading it, all on
    // the tick asked, Loum's passes coming after the second slot. TraitComponentsTests' masons and their job.
    private sealed class Hiring : ISystem, ICommandHandler<Hire>
    {
        private readonly SpawnSystem _spawning;

        public Hiring(SystemSetup setup)
        {
            _spawning = setup.SpawnSystem();
            setup.Handle(this);
        }

        // Ids its next pass gives a job, cleared once given.
        public List<long> Next { get; } = [];

        public void Handle(in Tick tick, in Command<Hire> command) =>
            _spawning.Add(new SimId(command.Value.Id), new Job(1));

        public void Run(in Tick tick)
        {
            foreach (var id in Next)
                _spawning.Add(new SimId(id), new Job(1));
            Next.Clear();
        }
    }

    [ConsoleHidden]
    internal readonly record struct Hire(long Id);

    [Fact]
    public void A_grant_given_in_a_pass_holds_its_trait_and_modifiers_on_that_tick_as_one_a_handler_gives()
    {
        var data = TestSims.Load(TraitComponentsTests.Text);
        Sim Masons(out Hiring hiring)
        {
            var sim = new Sim(
                1,
                data,
                SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("mason"), 2),
                threads: 1
            );
            Hiring? made = null;
            sim.Add(setup => made = new Hiring(setup));
            hiring = made!; // !: Add ran the factory
            sim.Step();
            return sim;
        }
        using var byHandler = Masons(out _);
        using var byPass = Masons(out var hiring);

        byHandler.Send(0, new Hire(1));
        hiring.Next.Add(1);
        byHandler.Step();
        byPass.Step();

        // busy's 5 and the `while` reading it, 10, on the tick asked.
        Assert.Equal([(1L, 4_500), (2L, 3_000)], Rates(byPass));
        Assert.Equal(Rates(byHandler), Rates(byPass));
        Assert.Equal([1L], Busy(byPass));
    }

    // Asks from its pass on another thread than the sim's, keeping the refusal.
    private sealed class AskingAside(SystemSetup setup) : ISystem
    {
        private readonly SpawnSystem _spawning = setup.SpawnSystem();

        public string? Refused { get; private set; }

        public void Run(in Tick tick)
        {
            var aside = new Thread(() =>
            {
                try
                {
                    _spawning.Add<Asleep>(new SimId(1));
                }
                catch (InvalidOperationException refusal)
                {
                    Refused = refusal.Message;
                }
            });
            aside.Start();
            aside.Join();
        }
    }

    [Fact]
    public void An_ask_from_another_thread_during_a_pass_is_refused_saying_why()
    {
        using var sim = new Sim(1, Data, Beasts.Start(Data), threads: 1);
        AskingAside? made = null;
        sim.Add(setup => made = new AskingAside(setup));

        sim.Step();

        Assert.StartsWith(
            "A system's pass asks on the sim's thread, the one it runs on (decision 512)",
            made!.Refused // !: Add ran the factory
        );
        Assert.Empty(Holders(sim));
    }

    // Each tick, by each cub's id and the tick alone: Pace added or taken off, Asleep given or taken, a cub removed now
    // and then; a cub spawned every fourth tick, one a tick, so its id never hangs on the rows' order; and a command's
    // Pace asked of the same ids by its handler. Nothing kept: a load goes on as the run that never saved.
    private sealed class Herding : ISystem, ICommandHandler<Ask>
    {
        private readonly SpawnSystem _spawning;
        private readonly Id<BeastEntry> _cub = Data.Find<BeastEntry>("cub");
        private readonly NestedQuery _cubs;

        public Herding(SystemSetup setup)
        {
            _spawning = setup.SpawnSystem();
            _cubs = NestedQuery.Build(setup.World);
            setup.Handle(this);
        }

        public void Handle(in Tick tick, in Command<Ask> command) =>
            _spawning.Add(new SimId(command.Value.Id), new Pace { Santé = command.Value.Value });

        public void Run(in Tick tick)
        {
            var now = tick.Number;
            foreach (var row in _cubs)
            {
                var id = row.SimId;
                switch ((id.Value + now) % 6)
                {
                    case 0:
                        _spawning.Add(id, new Pace { Santé = (int)now });
                        break;
                    case 2:
                        _spawning.Remove<Pace>(id);
                        break;
                    case 3:
                        _spawning.Add<Asleep>(id);
                        break;
                    case 5:
                        _spawning.Remove<Asleep>(id);
                        break;
                    default:
                        break;
                }
                if (id.Value % 5 == 0 && now % 10 == 5)
                    _spawning.Despawn(id);
            }
            if (now % 4 == 0)
                _ = _spawning.Spawn(_cub, new Nest { Eggs = (int)now });
        }
    }

    private static void AddHerding(Sim sim)
    {
        sim.Add(static setup => new Herding(setup));
        Beasts.AddSystems(sim, Data);
    }

    // The test game herded for 22 ticks at that many threads, split from 2 rows a worker, commands asking of the ids the
    // passes ask of on some ticks, of the start's cubs the herd keeps: saved after a tick whose pass asked.
    private static Sim Herded(int threads)
    {
        long[] kept = [1, 2, 3, 4, 6, 7, 8];
        var sim = SimColumns.NewSplit(1, Data, Beasts.Start(Data), threads, rowsPerWorker: 2);
        AddHerding(sim);
        for (var tick = 1; tick <= 22; tick++)
        {
            if (tick % 3 == 0)
            {
                sim.Send(0, new Ask(kept[tick % kept.Length], How.AddPace, -tick));
                sim.Send(1, new Ask(kept[(tick + 3) % kept.Length], How.AddPace, tick));
            }
            sim.Step();
        }
        return sim;
    }

    [Fact]
    public void Asks_from_passes_give_the_same_units_and_checksum_at_1_and_4_threads()
    {
        using var one = Herded(threads: 1);
        using var four = Herded(threads: 4);

        Assert.True(four.SplitPasses > 0);
        Assert.Equal([1L, 2, 3, 4, 6, 7, 8, 9, 11, 12, 13], Ids(one)); // 5 and 10 removed, a cub every fourth tick
        Assert.NotEmpty(Holders(one));
        Assert.Equal(Ids(one), Ids(four));
        Assert.Equal(Holders(one), Holders(four));
        Assert.Equal(one.Checksum(), four.Checksum());
    }

    [Fact]
    public void A_save_after_ticks_whose_passes_asked_loads_and_goes_on_as_the_run_that_never_saved()
    {
        Assert.Empty(SaveKit.Continuation(Data, Herded, AddHerding, After));
    }

    private static Entity Of(World world, long id)
    {
        using var query = world.Query().With<SimId>(Access.Read).BuildTransient();
        foreach (var chunk in query)
        {
            var ids = chunk.ReadField<SimId>(0);
            for (var i = 0; i < ids.Length; i++)
            {
                if (ids[i].Value == id)
                    return chunk.Entities[i];
            }
        }
        return Entity.None;
    }

    // Every living SimId, in order.
    private static long[] Ids(Sim sim)
    {
        var ids = new List<long>();
        using (var query = sim.World.Query().With<SimId>(Access.Read).BuildTransient())
        {
            foreach (var chunk in query)
            {
                foreach (var id in chunk.ReadField<SimId>(0))
                    ids.Add(id.Value);
            }
        }
        ids.Sort();
        return [.. ids];
    }

    // Who holds each of Pace and Asleep, and with what, in id order.
    private static (long Id, int? Santé, bool Asleep)[] Holders(Sim sim)
    {
        var held = new List<(long, int?, bool)>();
        using var query = sim.World.Query().With<SimId>(Access.Read).BuildTransient();
        foreach (var chunk in query)
        {
            var ids = chunk.ReadField<SimId>(0);
            for (var i = 0; i < ids.Length; i++)
            {
                var entity = chunk.Entities[i];
                var pace = sim.World.Has<Pace>(entity);
                var asleep = sim.World.Has<Asleep>(entity);
                if (pace || asleep)
                    held.Add((ids[i].Value, pace ? sim.World.Get<Pace>(entity).Santé : null, asleep));
            }
        }
        held.Sort();
        return [.. held];
    }

    // The ids of Pace's holders, in their rows' order.
    private static long[] RowsHolding(Sim sim)
    {
        var ids = new List<long>();
        using var query = sim.World.Query().With<SimId>(Access.Read).With<Pace>(Access.Read).BuildTransient();
        foreach (var chunk in query)
        {
            foreach (var id in chunk.ReadField<SimId>(0))
                ids.Add(id.Value);
        }
        return [.. ids];
    }

    private static (long Id, int Rate)[] Rates(Sim sim)
    {
        var rates = new List<(long, int)>();
        foreach (var row in BuilderQuery.Build(sim.World))
            rates.Add((row.SimId.Value, row.Builder.Rate.Value));
        return rates.AsValueEnumerable().Order().ToArray();
    }

    private static long[] Busy(Sim sim)
    {
        var ids = new List<long>();
        foreach (var row in BusyQuery.Build(sim.World))
            ids.Add(row.SimId.Value);
        return ids.AsValueEnumerable().Order().ToArray();
    }
}

// Every cub, by its nest: what Herding asks of.
[Read<SimId>, With<Nest>]
internal readonly partial struct NestedQuery;
