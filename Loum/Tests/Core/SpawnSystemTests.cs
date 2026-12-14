using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;
using Loum.TestSupport;

namespace Loum.Tests.Core;

/// <summary>
/// The SpawnSystem (decision 507): a command's handler asks it for an entity, the id given at once from the sim's
/// counter, and it's made, or removed, at the system's slot right after the commands, in id order.
/// </summary>
public sealed class SpawnSystemTests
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

    // A cub asked for, its nest starting with Eggs, or its prefab's nest when Eggs is negative; or a pup.
    [ConsoleHidden]
    internal readonly record struct SpawnBeast(int Eggs, bool Pup = false);

    // The removal of a beast, by its SimId.
    [ConsoleHidden]
    internal readonly record struct DespawnBeast(long Id);

    // A spawn asked with what's refused: 0 a SimId, 1 a shared banner, 2 a nest on a pup, 3 an entry of another load.
    [ConsoleHidden]
    internal readonly record struct SpawnWrong(int How);

    // Asks the SpawnSystem what its commands say; when told to keep, keeps what it gave or refused, and the nests
    // of what it was given as its pass, the first after the slot, reads them.
    private sealed class Spawner : ISystem, ICommandHandler<SpawnBeast>, ICommandHandler<DespawnBeast>
    {
        private readonly SpawnSystem _spawning;
        private readonly World _world;
        private readonly Id<BeastEntry> _cub;
        private readonly Id<BeastEntry> _pup;
        private readonly bool _keep;

        public Spawner(SystemSetup setup, GameData data, bool keep)
        {
            _spawning = setup.SpawnSystem();
            _world = setup.World;
            _cub = data.Find<BeastEntry>("cub");
            _pup = data.Find<BeastEntry>("pup");
            _keep = keep;
            setup.Handle<SpawnBeast>(this);
            setup.Handle<DespawnBeast>(this);
        }

        public List<SimId> Given { get; } = [];

        public List<string> Refused { get; } = [];

        // What DespawnAsked said of each despawn's id, before it was asked.
        public List<bool> Asked { get; } = [];

        // What EntryOf said of each despawn's id, before it was asked.
        public List<Id<BeastEntry>?> Entries { get; } = [];

        // Its SpawnSystem, for a test's read between two ticks.
        public SpawnSystem SpawnSystem => _spawning;

        public List<(long Id, int Eggs)> Nests { get; } = [];

        public void Handle(in Tick tick, in Command<SpawnBeast> command)
        {
            var (eggs, pup) = command.Value;
            SimId id;
            if (pup)
                id = _spawning.Spawn(_pup);
            else if (eggs < 0)
                id = _spawning.Spawn(_cub);
            else
                id = _spawning.Spawn(_cub, new Nest { Eggs = eggs });
            if (_keep)
                Given.Add(id);
        }

        public void Handle(in Tick tick, in Command<DespawnBeast> command)
        {
            Asked.Add(_spawning.DespawnAsked(new SimId(command.Value.Id)));
            Entries.Add(_spawning.EntryOf<BeastEntry>(new SimId(command.Value.Id)));
            try
            {
                _spawning.Despawn(new SimId(command.Value.Id));
            }
            catch (InvalidOperationException refused)
            {
                Refused.Add(refused.Message);
            }
        }

        public void Run(in Tick tick)
        {
            if (!_keep)
                return;
            foreach (var id in Given)
            {
                var entity = Of(_world, id.Value);
                if (!entity.IsNone && _world.Has<Nest>(entity))
                    Nests.Add((id.Value, _world.Get<Nest>(entity).Eggs));
            }
            Given.Clear();
        }
    }

    // Asks with what's refused, and keeps each refusal.
    private sealed class Wrong : ISystem, ICommandHandler<SpawnWrong>
    {
        private static readonly GameData Other = Load();

        private readonly SpawnSystem _spawning;
        private readonly Id<BeastEntry> _cub;
        private readonly Id<BeastEntry> _pup;

        public Wrong(SystemSetup setup)
        {
            _spawning = setup.SpawnSystem();
            _cub = Data.Find<BeastEntry>("cub");
            _pup = Data.Find<BeastEntry>("pup");
            setup.Handle<SpawnWrong>(this);
        }

        public List<string> Refused { get; } = [];

        public void Handle(in Tick tick, in Command<SpawnWrong> command)
        {
            try
            {
                _ = command.Value.How switch
                {
                    0 => _spawning.Spawn(_cub, new SimId(5)),
                    1 => _spawning.Spawn(_cub, new Banner { Color = 1 }),
                    2 => _spawning.Spawn(_pup, new Nest()),
                    _ => _spawning.Spawn(Other.Find<BeastEntry>("cub")),
                };
            }
            catch (Exception refused) when (refused is InvalidOperationException or ArgumentException)
            {
                Refused.Add(refused.Message);
            }
        }

        public void Run(in Tick tick) { }
    }

    // Asks for a cub in its pass, made at the second slot (decision 512): SecondSlotTests has the rest.
    private sealed class AskingInItsPass(SystemSetup setup) : ISystem
    {
        private readonly SpawnSystem _spawning = setup.SpawnSystem();
        private readonly Id<BeastEntry> _cub = Data.Find<BeastEntry>("cub");

        public List<SimId> Given { get; } = [];

        public void Run(in Tick tick) => Given.Add(_spawning.Spawn(_cub));
    }

    // The test game with the spawner added first, so its pass is the first after the slot.
    private static Sim New(out Spawner spawner, int threads = 1, bool keep = true)
    {
        var sim = SimColumns.NewSplit(1, Data, Beasts.Start(Data), threads, rowsPerWorker: 2);
        Spawner? made = null;
        sim.Add(setup => made = new Spawner(setup, Data, keep));
        Beasts.AddSystems(sim, Data);
        spawner = made!; // !: Add ran the factory
        return sim;
    }

    private static void AddSystems(Sim sim)
    {
        sim.Add(static setup => new Spawner(setup, Data, keep: false));
        Beasts.AddSystems(sim, Data);
    }

    // The test game played with spawns and despawns on several ticks, at that many threads, split from 2 rows a worker.
    private static Sim Played(int threads)
    {
        var sim = New(out _, threads, keep: false);
        sim.Step();
        sim.Send(0, new SpawnBeast(3));
        sim.Send(0, new SpawnBeast(-1, Pup: true));
        sim.Send(1, new DespawnBeast(2));
        sim.Step();
        for (var i = 0; i < 6; i++)
            sim.Step();
        sim.Send(0, new DespawnBeast(9));
        sim.Send(0, new SpawnBeast(-1));
        sim.Send(0, new SpawnBeast(7));
        sim.Step();
        for (var i = 0; i < 12; i++)
            sim.Step();
        return sim;
    }

    private static Entity Of(World world, long id)
    {
        using var query = world.Query().With<SimId>(Access.Read).BuildTransient();
        foreach (var chunk in query)
        {
            var ids = chunk.Field<SimId>(0);
            for (var i = 0; i < ids.Length; i++)
            {
                if (ids[i].Value == id)
                    return chunk.Entities[i];
            }
        }
        return Entity.None;
    }

    // Every living entity with its SimId, from one pass over the SimId columns: what a lookup must find.
    private static List<(SimId Id, Entity Entity)> Living(Sim sim)
    {
        var living = new List<(SimId, Entity)>();
        using var query = sim.World.Query().With<SimId>(Access.Read).BuildTransient();
        foreach (var chunk in query)
        {
            var ids = chunk.ReadField<SimId>(0);
            for (var i = 0; i < ids.Length; i++)
                living.Add((ids[i], chunk.Entities[i]));
        }
        return living;
    }

    // Every living SimId, in order.
    private static long[] Ids(Sim sim)
    {
        var ids = new List<long>();
        using (var query = sim.World.Query().With<SimId>(Access.Read).BuildTransient())
        {
            foreach (var chunk in query)
            {
                foreach (var id in chunk.Field<SimId>(0))
                    ids.Add(id.Value);
            }
        }
        ids.Sort();
        return [.. ids];
    }

    [Fact]
    public void Two_spawns_and_a_despawn_asked_on_a_tick_are_applied_at_the_slot_with_the_ids_given_when_asked()
    {
        using var sim = New(out var spawner);
        sim.Step();

        sim.Send(0, new SpawnBeast(5));
        sim.Send(0, new DespawnBeast(3));
        sim.Send(1, new SpawnBeast(-1, Pup: true));
        sim.Step();

        // Asked in (player, sequence) order: the cub 9, the pup 10, the start's 8 cubs being 1 to 8. The cub was there,
        // with the nest it was given, for the first system after the slot.
        Assert.Equal([(9L, 5)], spawner.Nests);
        Assert.Equal([1L, 2, 4, 5, 6, 7, 8, 9, 10], Ids(sim));
        Assert.Equal(11, sim.State.Read().NextSimId);
        var cub = Of(sim.World, 9);
        Assert.Equal(sim.Content.PrefabOf(Data.Find<BeastEntry>("cub")), sim.World.Get<OwnPrefab>(cub).Prefab);
        var pup = Of(sim.World, 10);
        Assert.Equal(sim.Content.PrefabOf(Data.Find<BeastEntry>("pup")), sim.World.Get<OwnPrefab>(pup).Prefab);
        Assert.False(sim.World.Has<Nest>(pup)); // its prefab's traits: no nest
        Assert.Empty(spawner.Refused);
    }

    [Fact]
    public void A_spawn_with_no_value_starts_from_its_prefabs()
    {
        using var sim = New(out var spawner);

        sim.Send(0, new SpawnBeast(-1));
        sim.Step();

        Assert.Equal([(9L, 1)], spawner.Nests); // the data's `nest: { eggs: 1 }`
    }

    [Fact]
    public void Spawns_past_the_systems_first_room_each_keep_their_id_and_value()
    {
        using var sim = New(out var spawner);

        for (var eggs = 0; eggs < 20; eggs++)
            sim.Send(0, new SpawnBeast(eggs));
        sim.Step();

        Assert.Equal(
            [.. ValueEnumerable.Range(0, 20).Select(static eggs => (9L + eggs, eggs))],
            spawner.Nests.AsValueEnumerable().ToArray()
        );
    }

    [Fact]
    public void The_spawn_system_added_as_a_game_system_refuses_to_run()
    {
        using var sim = new Sim(1, Data, Beasts.Start(Data), threads: 1);
        sim.Add(static setup => setup.SpawnSystem());

        var error = Assert.Throws<InvalidOperationException>(sim.Step);

        Assert.StartsWith("The SpawnSystem runs at its own slot", error.Message);
    }

    [Fact]
    public void A_despawn_of_an_id_asked_on_the_same_tick_makes_it_and_removes_it_and_its_id_is_never_given_again()
    {
        using var sim = New(out var spawner);

        sim.Send(0, new SpawnBeast(2));
        sim.Send(0, new DespawnBeast(9));
        sim.Send(0, new SpawnBeast(2));
        sim.Step();

        Assert.Empty(spawner.Refused);
        Assert.Equal([1L, 2, 3, 4, 5, 6, 7, 8, 10], Ids(sim));
        Assert.Equal(11, sim.State.Read().NextSimId);
    }

    [Fact]
    public void A_despawn_of_an_id_neither_alive_nor_asked_or_asked_twice_is_refused_saying_why()
    {
        using var sim = New(out var spawner);
        sim.Step();

        sim.Send(0, new DespawnBeast(42)); // never given
        sim.Send(0, new DespawnBeast(4));
        sim.Send(0, new DespawnBeast(4)); // asked already
        sim.Step();
        sim.Send(0, new DespawnBeast(4)); // gone
        sim.Step();

        Assert.Equal(
            [
                "No entity alive or asked for has id 42: only one is removed (decision 507).",
                "The removal of 4 is asked already this tick: ask once (decision 507).",
                "No entity alive or asked for has id 4: only one is removed (decision 507).",
            ],
            spawner.Refused
        );
        Assert.Equal([1L, 2, 3, 5, 6, 7, 8], Ids(sim));
        Assert.Equal([false, false, true, false], spawner.Asked); // the second of the tick told it's asked, the next tick's not
    }

    // EntryOf is Spawn's mirror (#280): an entity's own entry, a cub's the cub though its prefab's base is the wolves'
    // clan; none for an id no entity alive has, one never given, one removed, or one asked this tick, made at the slot.
    [Fact]
    public void An_entitys_entry_is_the_one_it_was_spawned_from_and_none_for_an_id_no_entity_alive_has()
    {
        using var sim = New(out var spawner);
        var (cub, pup) = (Data.Find<BeastEntry>("cub"), Data.Find<BeastEntry>("pup"));
        sim.Step();
        sim.Send(0, new SpawnBeast(-1, Pup: true)); // 9
        sim.Step();

        sim.Send(0, new SpawnBeast(-1)); // 10, asked this tick
        sim.Send(0, new DespawnBeast(10));
        sim.Send(0, new DespawnBeast(4));
        sim.Send(0, new DespawnBeast(4)); // asked already: still alive until the slot, refused
        sim.Step();

        Assert.Same(cub, spawner.SpawnSystem.EntryOf<BeastEntry>(new SimId(1))); // the start's
        Assert.Same(pup, spawner.SpawnSystem.EntryOf<BeastEntry>(new SimId(9)));
        Assert.Equal([null, cub, cub], spawner.Entries); // 10 not made yet when asked; 4 alive, its removal asked or not
        Assert.Single(spawner.Refused);
        Assert.Null(spawner.SpawnSystem.EntryOf<BeastEntry>(new SimId(4))); // removed
        Assert.Null(spawner.SpawnSystem.EntryOf<BeastEntry>(new SimId(42))); // never given
        Assert.Null(spawner.SpawnSystem.EntryOf<BeastEntry>(default));
    }

    [Fact]
    public void A_spawn_with_a_value_it_cant_start_with_or_an_entry_of_another_load_is_refused_saying_why()
    {
        using var sim = new Sim(1, Data, Beasts.Start(Data), threads: 1);
        Wrong? made = null;
        sim.Add(setup => made = new Wrong(setup));
        var wrong = made!; // !: Add ran the factory

        for (var how = 0; how < 4; how++)
            sim.Send(0, new SpawnWrong(how));
        sim.Step();

        Assert.Equal(4, wrong.Refused.Count);
        Assert.StartsWith("A spawn's SimId is the SpawnSystem's to give", wrong.Refused[0]);
        Assert.StartsWith("Banner isn't a [State], a [Derived] or a [Fixed]", wrong.Refused[1]);
        Assert.StartsWith("This `beasts` entry's prefab gives no Nest", wrong.Refused[2]);
        Assert.StartsWith("This id of `beasts` comes from another load of the data", wrong.Refused[3]);
        Assert.Equal(9, sim.State.Read().NextSimId); // nothing refused took an id
        Assert.Equal(8, Ids(sim).Length);
    }

    [Fact]
    public void A_spawn_asked_in_a_systems_pass_gets_the_next_id_and_is_made_on_that_tick()
    {
        using var sim = new Sim(1, Data, Beasts.Start(Data), threads: 1);
        AskingInItsPass? made = null;
        sim.Add(setup => made = new AskingInItsPass(setup));
        var asking = made!; // !: Add ran the factory

        sim.Step();
        sim.Step();

        Assert.Equal([new SimId(9), new SimId(10)], asking.Given);
        Assert.Equal([1L, 2, 3, 4, 5, 6, 7, 8, 9, 10], Ids(sim));
    }

    [Fact]
    public void A_spawn_asked_between_two_ticks_is_refused_saying_why()
    {
        using var sim = new Sim(1, Data, Beasts.Start(Data), threads: 1);
        SpawnSystem? spawning = null;
        sim.Add(setup =>
        {
            spawning = setup.SpawnSystem();
            return new AskingInItsPass(setup);
        });

        var error = Assert.Throws<InvalidOperationException>(() =>
            spawning!.Spawn(Data.Find<BeastEntry>("cub")) // !: Add ran the factory
        );
        var despawn = Assert.Throws<InvalidOperationException>(() => spawning!.Despawn(new SimId(1))); // !: as above

        Assert.StartsWith(
            "Nothing spawns, removes or changes an entity after the tick's second slot nor between two ticks (decisions 507 and 512)",
            error.Message
        );
        Assert.Equal(error.Message, despawn.Message);
    }

    [Fact]
    public void The_spawn_system_is_the_factorys_alone()
    {
        using var sim = new Sim(1, Data, Beasts.Start(Data), threads: 1);
        SystemSetup? kept = null;
        sim.Add(setup =>
        {
            kept = setup;
            return new AskingInItsPass(setup);
        });

        Assert.Throws<InvalidOperationException>(() => kept!.SpawnSystem()); // !: Add ran the factory
    }

    [Fact]
    public void A_spawned_units_stats_are_computed_on_its_first_tick_as_a_starting_units_are()
    {
        var calm = Data.Stat(new StatKey("calm", "value"));
        using var started = new Sim(1, Data, Beasts.Start(Data), threads: 1);
        started.Step();
        var first = Of(started.World, 1);
        var expected = started.World.Get<StatValue>(first, started.Content.KeyOf(calm)).Value;

        using var sim = New(out _);
        Steps(sim, 5);
        sim.Send(0, new SpawnBeast(-1));
        sim.Step();

        var cub = Of(sim.World, 9);
        Assert.False(sim.World.Get<StatsDirty>(cub).Value);
        Assert.Equal(expected, sim.World.Get<StatValue>(cub, sim.Content.KeyOf(calm)).Value);
    }

    [Fact]
    public void Spawns_and_despawns_give_the_same_checksum_at_1_and_4_threads()
    {
        using var one = Played(threads: 1);
        using var four = Played(threads: 4);

        Assert.True(four.SplitPasses > 0);
        Assert.Equal([1L, 3, 4, 5, 6, 7, 8, 10, 11, 12], Ids(one));
        Assert.Equal(Ids(one), Ids(four));
        Assert.Equal(one.Checksum(), four.Checksum());
    }

    [Fact]
    public void A_save_after_spawns_and_despawns_loads_with_them_and_goes_on_as_the_run_that_never_saved()
    {
        Assert.Empty(SaveKit.Continuation(Data, Played, AddSystems, After));
    }

    [Fact]
    public void A_spawn_after_a_load_gets_the_id_the_run_that_never_saved_gives()
    {
        var folder = Directory.CreateTempSubdirectory("loum-spawning-");
        try
        {
            using var played = Played(threads: 1);
            var path = Path.Combine(folder.FullName, "a.sav");
            Save(played, path);
            using var loaded =
                Sim.Load(path, Data, SaveCheck.Strict, AddSystems, threads: 1).Sim
                ?? throw new InvalidOperationException("The save was refused.");

            played.Send(0, new SpawnBeast(4));
            loaded.Send(0, new SpawnBeast(4));
            played.Step();
            loaded.Step();

            Assert.Equal(Ids(played), Ids(loaded));
            Assert.Equal(13, Ids(loaded)[^1]);
            Assert.Equal(played.Checksum(), loaded.Checksum());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void The_tests_doors_spawn_and_remove_at_once_between_two_ticks_through_the_system()
    {
        using var sim = New(out _);
        sim.Step();

        var spawned = SimUnits.Spawn(sim, Data.Find<BeastEntry>("pup"));
        SimUnits.Delete(sim, new SimId(2));

        Assert.Equal(new SimId(9), spawned);
        Assert.Equal([1L, 3, 4, 5, 6, 7, 8, 9], Ids(sim));
        Assert.Throws<InvalidOperationException>(() => SimUnits.Delete(sim, new SimId(2)));
        sim.Send(0, new SpawnBeast(-1));
        sim.Step();
        Assert.Equal(10, Ids(sim)[^1]); // the counter the doors moved
    }

    // ---------- decision 141: an entity found by its SimId

    [Fact]
    public void Each_living_id_finds_its_entity_after_the_start_and_spawns_and_removals_over_several_ticks()
    {
        using var sim = Played(threads: 1);

        var living = Living(sim);

        Assert.Equal(10, living.Count); // 1, 3 to 8, 10 to 12: 2 and 9 removed
        foreach (var (id, entity) in living)
            Assert.Equal(entity, sim.SpawnSystem.Find(id));
    }

    [Fact]
    public void A_removed_id_an_id_never_given_and_0_find_none()
    {
        using var sim = Played(threads: 1);
        var next = sim.State.Read().NextSimId;

        Assert.Equal(13, next);
        foreach (var id in (long[])[2, 9, next, next + 1, 1_000, 0, -1])
        {
            Assert.True(sim.SpawnSystem.Find(new SimId(id)).IsNone, $"{id} found an entity");
            Assert.True(sim.SpawnSystem.SlotOf(new SimId(id)).IsNone, $"{id}'s slot holds one"); // not only Find's check
        }
    }

    [Fact]
    public void A_start_of_more_than_one_spawn_batch_finds_each_unit_by_its_id()
    {
        using var sim = new Sim(
            1,
            Data,
            Beasts.Start(Data, cubs: 5_000).Spawn(Data.Find<BeastEntry>("pup"), 3),
            threads: 1
        );

        var living = Living(sim);

        Assert.Equal(5_003, living.Count); // past SimContent's batch of 4,096
        foreach (var (id, entity) in living)
            Assert.Equal(entity, sim.SpawnSystem.Find(id));
        Assert.True(sim.SpawnSystem.Find(new SimId(5_004)).IsNone);
    }

    [Fact]
    public void A_spawn_removed_on_the_tick_its_asked_finds_none_and_its_id_goes_to_nothing_after()
    {
        using var sim = New(out var spawner);

        sim.Send(0, new SpawnBeast(2));
        sim.Send(0, new DespawnBeast(9));
        sim.Step();
        sim.Send(0, new SpawnBeast(2));
        sim.Step();

        Assert.Empty(spawner.Refused);
        Assert.True(sim.SpawnSystem.Find(new SimId(9)).IsNone);
        Assert.True(sim.SpawnSystem.SlotOf(new SimId(9)).IsNone); // made then removed at the slot: no stale slot
        Assert.Equal(Of(sim.World, 10), sim.SpawnSystem.Find(new SimId(10))); // the next spawn's id is the next one
        Assert.False(sim.SpawnSystem.Find(new SimId(10)).IsNone);
    }

    [Fact]
    public void An_entity_removed_outside_the_spawn_system_finds_none()
    {
        using var sim = New(out _);
        sim.Step();

        sim.World.Delete(Of(sim.World, 3)); // a test's door, past the lookup: its slot still holds the handle

        Assert.False(sim.SpawnSystem.SlotOf(new SimId(3)).IsNone);
        Assert.True(sim.SpawnSystem.Find(new SimId(3)).IsNone);
    }

    [Fact]
    public void After_a_load_each_id_finds_the_loaded_worlds_entity_and_a_removed_one_none()
    {
        var folder = Directory.CreateTempSubdirectory("loum-spawning-");
        try
        {
            using var played = Played(threads: 1);
            var path = Path.Combine(folder.FullName, "a.sav");
            Save(played, path);

            using var loaded =
                Sim.Load(path, Data, SaveCheck.Strict, AddSystems, threads: 1).Sim
                ?? throw new InvalidOperationException("The save was refused.");

            var living = Living(loaded);
            Assert.Equal(Ids(played), Ids(loaded));
            foreach (var (id, entity) in living)
                Assert.Equal(entity, loaded.SpawnSystem.Find(id));
            // The loaded world's handles, not the saved one's: a removal and a spawn in play shifted the saved ones.
            Assert.Contains(living, unit => unit.Entity != played.SpawnSystem.Find(unit.Id));
            Assert.True(loaded.SpawnSystem.Find(new SimId(2)).IsNone);
            Assert.True(loaded.SpawnSystem.Find(new SimId(9)).IsNone);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_despawn_after_a_load_removes_its_entity_and_ends_as_the_run_that_never_saved()
    {
        var folder = Directory.CreateTempSubdirectory("loum-spawning-");
        try
        {
            using var played = Played(threads: 1);
            var path = Path.Combine(folder.FullName, "a.sav");
            Save(played, path);
            using var loaded =
                Sim.Load(path, Data, SaveCheck.Strict, AddSystems, threads: 1).Sim
                ?? throw new InvalidOperationException("The save was refused.");

            foreach (var sim in (Sim[])[played, loaded])
            {
                sim.Send(0, new DespawnBeast(4)); // one of the start's
                sim.Send(0, new DespawnBeast(11)); // one spawned in play
                Steps(sim, 3);
            }

            Assert.Equal([1L, 3, 5, 6, 7, 8, 10, 12], Ids(loaded));
            Assert.Equal(Ids(played), Ids(loaded));
            Assert.Equal(played.Checksum(), loaded.Checksum());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // On the sim's thread, which an await would leave.
    private static void Save(Sim sim, string path)
    {
        using var capture = sim.Capture();
        capture.WriteAsync(path).GetAwaiter().GetResult();
    }

    private static void Steps(Sim sim, int count)
    {
        for (var i = 0; i < count; i++)
            sim.Step();
    }
}
