using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;
using Loum.TestSupport;

namespace Loum.Tests.Core;

/// <summary>
/// A unit's state added and removed in play (decision 510): a command's handler asks the Spawning system to add a
/// component to an entity or take one off, applied at the system's slot right after the commands, in id order with its
/// spawns and removals, each id's in the order they were asked. Saved as any component, a load giving it back.
/// </summary>
public sealed class StateInPlayTests
{
    private static readonly GameData Data = Load();

    private const int After = 30; // ticks a load runs beside its original

    private static GameData Load() =>
        GameData
            .Load(
                [("beasts.yaml", Beasts.Text)],
                Loum.TestGame.LoumGame.Definition,
                Path.Combine(Path.GetTempPath(), "loum-no-assets")
            )
            .Data!; // !: the game's data has no error

    private enum How
    {
        AddPace, // a [State] none of the beasts' templates gives, with its value
        AddAsleep, // a [Tag] none of them gives
        RemovePace,
        RemoveAsleep,
        RemoveNest, // refused: a [State] the cub's template gives
        AddNest, // the template's Nest, its value replaced with Value eggs
        Spawn, // a cub, its id the next
        Despawn,
        AddBanner, // refused: a [SharedState]
        AddPaceAsTag, // refused: a [State] given no value
        RemoveReach, // refused: a [Fixed]
        RemoveSimId, // refused: Loum's own
    }

    // What a handler asks of the Spawning system for `Id`, `Value` a Pace's.
    private readonly record struct Change(long Id, How How, int Value = 0);

    // Asks the Spawning system what its commands say, and keeps each refusal and each spawn's id.
    private sealed class Changer : ISystem, ICommandHandler<Change>
    {
        private readonly Spawning _spawning;
        private readonly Id<BeastEntry> _cub;

        public Changer(SystemSetup setup)
        {
            _spawning = setup.Spawning();
            _cub = Data.Find<BeastEntry>("cub");
            setup.Handle(this);
        }

        public List<string> Refused { get; } = [];

        public List<SimId> Spawned { get; } = [];

        public void Handle(in Tick tick, in Command<Change> command)
        {
            var id = new SimId(command.Value.Id);
            try
            {
                switch (command.Value.How)
                {
                    case How.AddPace:
                        _spawning.Add(id, new Pace { Santé = command.Value.Value });
                        break;
                    case How.AddAsleep:
                        _spawning.Add<Asleep>(id);
                        break;
                    case How.RemovePace:
                        _spawning.Remove<Pace>(id);
                        break;
                    case How.RemoveAsleep:
                        _spawning.Remove<Asleep>(id);
                        break;
                    case How.RemoveNest:
                        _spawning.Remove<Nest>(id);
                        break;
                    case How.AddNest:
                        _spawning.Add(id, new Nest { Eggs = command.Value.Value });
                        break;
                    case How.Spawn:
                        Spawned.Add(_spawning.Spawn(_cub));
                        break;
                    case How.Despawn:
                        _spawning.Despawn(id);
                        break;
                    case How.AddBanner:
                        _spawning.Add(id, new Banner { Color = 1 });
                        break;
                    case How.AddPaceAsTag:
                        _spawning.Add<Pace>(id);
                        break;
                    case How.RemoveReach:
                        _spawning.Remove<Reach>(id);
                        break;
                    default:
                        _spawning.Remove<SimId>(id);
                        break;
                }
            }
            catch (InvalidOperationException refused)
            {
                Refused.Add(refused.Message);
            }
        }

        public void Run(in Tick tick) { }
    }

    // Reads, in its pass, what the units of a command's ids hold: the first system after the slot.
    private sealed class Reader(SystemSetup setup) : ISystem
    {
        private readonly World _world = setup.World;

        public List<(long Id, int? Santé, bool Asleep)> Seen { get; } = [];

        // Each watched unit's eggs, before the game's Nesting lays any this tick.
        public List<(long Id, int? Eggs)> Nests { get; } = [];

        public long[] Watched { get; set; } = [];

        public void Run(in Tick tick)
        {
            foreach (var id in Watched)
            {
                var entity = Of(_world, id);
                Seen.Add(
                    (id, _world.Has<Pace>(entity) ? _world.Get<Pace>(entity).Santé : null, _world.Has<Asleep>(entity))
                );
                Nests.Add((id, _world.Has<Nest>(entity) ? _world.Get<Nest>(entity).Eggs : null));
            }
        }
    }

    // The test game with the changer added first, the reader after it, so the reader's pass is the first to see a tick's.
    private static Sim New(out Changer changer, out Reader reader, int threads = 1)
    {
        var sim = SimColumns.NewSplit(1, Data, Beasts.Start(Data), threads, rowsPerWorker: 2);
        Changer? made = null;
        Reader? read = null;
        sim.Add(setup => made = new Changer(setup));
        sim.Add(setup => read = new Reader(setup));
        Beasts.AddSystems(sim, Data);
        (changer, reader) = (made!, read!); // !: Add ran the factories
        return sim;
    }

    private static void AddSystems(Sim sim)
    {
        sim.Add(static setup => new Changer(setup));
        sim.Add(static setup => new Reader(setup));
        Beasts.AddSystems(sim, Data);
    }

    // The test game played with adds, removes, spawns and despawns over several ticks, at that many threads.
    private static Sim Played(int threads)
    {
        var sim = New(out _, out _, threads);
        sim.Step();
        sim.Send(0, new Change(3, How.AddPace, 5));
        sim.Send(0, new Change(5, How.AddAsleep));
        sim.Send(1, new Change(4, How.AddNest, 9)); // its template's nest, another value
        sim.Send(1, new Change(2, How.AddPace, 8));
        sim.Step();
        for (var i = 0; i < 6; i++)
            sim.Step();
        sim.Send(0, new Change(0, How.Spawn)); // 9
        sim.Send(0, new Change(9, How.AddAsleep));
        sim.Send(0, new Change(9, How.AddPace, 2));
        sim.Send(0, new Change(2, How.RemovePace));
        sim.Send(0, new Change(6, How.AddPace, 1));
        sim.Send(0, new Change(6, How.Despawn));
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
            var ids = chunk.ReadField<SimId>(0);
            for (var i = 0; i < ids.Length; i++)
            {
                if (ids[i].Value == id)
                    return chunk.Entities[i];
            }
        }
        return Entity.None;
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

    [Fact]
    public void Adds_and_removes_asked_on_a_tick_are_applied_at_the_slot_before_any_systems_pass()
    {
        using var sim = New(out var changer, out var reader);
        sim.Send(0, new Change(1, How.AddPace, 7)); // what play gives, taken off on the next tick
        sim.Step();
        reader.Watched = [1, 3, 4, 5];
        int Eggs(long id) => sim.World.Get<Nest>(Of(sim.World, id)).Eggs;
        var (one, three, five) = (Eggs(1), Eggs(3), Eggs(5)); // as the first tick left them

        sim.Send(0, new Change(3, How.AddPace, 5));
        sim.Send(0, new Change(5, How.AddAsleep));
        sim.Send(1, new Change(4, How.AddNest, 9)); // what its template gave, another value
        sim.Send(1, new Change(1, How.RemovePace));
        sim.Step();

        Assert.Empty(changer.Refused);
        Assert.Equal(
            [(1L, null, false), (3L, 5, false), (4L, null, false), (5L, null, true)],
            reader.Seen // the first pass saw them
        );
        Assert.Equal([(1L, one), (3L, three), (4L, 9), (5L, five)], reader.Nests); // the others keep theirs
        Assert.Equal(9, sim.State.Read().NextSimId); // a change takes no id
    }

    [Fact]
    public void Of_the_changes_asked_of_one_id_on_a_tick_the_last_asked_is_what_it_holds()
    {
        using var sim = New(out var changer, out _);
        sim.Step();

        sim.Send(0, new Change(1, How.AddPace, 1));
        sim.Send(0, new Change(1, How.AddPace, 2)); // its value replaced
        sim.Send(0, new Change(2, How.AddAsleep));
        sim.Send(0, new Change(2, How.RemoveAsleep)); // added, then taken off
        sim.Send(0, new Change(3, How.RemoveAsleep)); // none held: nothing done
        sim.Send(0, new Change(3, How.AddAsleep)); // then added
        sim.Send(0, new Change(4, How.RemovePace)); // none held: nothing done
        sim.Step();

        Assert.Empty(changer.Refused);
        Assert.Equal([(1L, 2, false), (3L, null, true)], Holders(sim));
    }

    [Fact]
    public void An_add_asked_again_on_a_later_tick_replaces_the_value_and_a_remove_takes_it_off()
    {
        using var sim = New(out var changer, out _);
        sim.Send(0, new Change(1, How.AddPace, 1));
        sim.Send(0, new Change(2, How.AddPace, 1));
        sim.Step();

        sim.Send(0, new Change(1, How.AddPace, 7));
        sim.Send(0, new Change(2, How.RemovePace));
        sim.Step();

        Assert.Empty(changer.Refused);
        Assert.Equal([(1L, 7, false)], Holders(sim));
    }

    [Fact]
    public void A_spawn_then_changes_of_its_id_on_one_tick_reach_the_entity_just_made()
    {
        using var sim = New(out var changer, out var reader);
        reader.Watched = [9];

        sim.Send(0, new Change(0, How.Spawn)); // 9
        sim.Send(0, new Change(9, How.AddPace, 4));
        sim.Send(0, new Change(9, How.AddAsleep));
        sim.Send(0, new Change(9, How.AddNest, 6));
        sim.Step();

        Assert.Empty(changer.Refused);
        Assert.Equal([new SimId(9)], changer.Spawned);
        Assert.Equal([(9L, 4, true)], reader.Seen);
        Assert.Equal([(9L, 6)], reader.Nests);
    }

    [Fact]
    public void A_component_its_template_gives_is_never_removed_but_its_value_is_replaced()
    {
        // Decision 510, on decision 508: the bake stays the truth about what a unit has. Asked of a living unit or of
        // one spawned this tick alike; a component play added is removed as ever.
        using var sim = New(out var changer, out var reader);
        sim.Step();
        reader.Watched = [3, 9];

        sim.Send(0, new Change(3, How.RemoveNest));
        sim.Send(0, new Change(0, How.Spawn)); // 9
        sim.Send(0, new Change(9, How.RemoveNest));
        sim.Send(0, new Change(3, How.AddNest, 4)); // replaced: allowed
        sim.Send(0, new Change(3, How.AddPace, 2));
        sim.Send(0, new Change(3, How.RemovePace)); // what play added: removed
        sim.Step();

        Assert.Equal(
            [
                "Nest is given by the template of 3: what the bake gives a unit is never taken off, only what play added (decision 510, on decision 508); a [State] the bake gives has its value replaced with Add.",
                "Nest is given by the template of 9: what the bake gives a unit is never taken off, only what play added (decision 510, on decision 508); a [State] the bake gives has its value replaced with Add.",
            ],
            changer.Refused
        );
        Assert.Equal([(3L, 4), (9L, 1)], reader.Nests);
        Assert.Empty(Holders(sim));
    }

    [Fact]
    public void A_change_asked_before_a_removal_of_its_id_is_applied_and_one_asked_after_it_refused()
    {
        using var sim = New(out var changer, out _);
        sim.Step();

        sim.Send(0, new Change(0, How.Spawn)); // 9: made, changed and removed at the slot
        sim.Send(0, new Change(9, How.AddPace, 4));
        sim.Send(0, new Change(9, How.Despawn));
        sim.Send(0, new Change(3, How.AddPace, 1));
        sim.Send(0, new Change(3, How.Despawn));
        sim.Send(0, new Change(3, How.AddAsleep)); // after its removal: refused
        sim.Send(0, new Change(9, How.RemovePace)); // as for one asked this tick
        sim.Step();

        Assert.Equal(
            [
                "The removal of 3 is asked already this tick: nothing is added to it nor removed from it after (decision 510). Ask DespawnAsked first.",
                "The removal of 9 is asked already this tick: nothing is added to it nor removed from it after (decision 510). Ask DespawnAsked first.",
            ],
            changer.Refused
        );
        Assert.True(Of(sim.World, 3).IsNone);
        Assert.True(Of(sim.World, 9).IsNone);
        Assert.Empty(Holders(sim));
    }

    [Fact]
    public void Changes_are_applied_in_id_order_whatever_order_they_were_asked_in()
    {
        // Two units moved into Pace's table on one tick: the rows land there in the order the changes are applied, which
        // is the ids', not the commands'.
        using var asked = New(out _, out _);
        using var reversed = New(out _, out _);
        asked.Step();
        reversed.Step();

        asked.Send(0, new Change(2, How.AddPace, 1));
        asked.Send(0, new Change(7, How.AddPace, 1));
        asked.Send(0, new Change(5, How.AddPace, 1));
        reversed.Send(0, new Change(7, How.AddPace, 1)); // one player's three, as many sequence numbers taken
        reversed.Send(0, new Change(5, How.AddPace, 1));
        reversed.Send(0, new Change(2, How.AddPace, 1));
        asked.Step();
        reversed.Step();

        Assert.Equal([2L, 5, 7], RowsHolding(asked));
        Assert.Equal([2L, 5, 7], RowsHolding(reversed));
        Assert.Equal(asked.Checksum(), reversed.Checksum());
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

    [Fact]
    public void A_change_of_what_isnt_a_state_or_a_tag_of_the_game_or_of_no_entity_is_refused_saying_why()
    {
        using var sim = New(out var changer, out _);
        sim.Step();

        sim.Send(0, new Change(1, How.AddBanner));
        sim.Send(0, new Change(1, How.AddPaceAsTag));
        sim.Send(0, new Change(1, How.RemoveReach));
        sim.Send(0, new Change(1, How.RemoveSimId));
        sim.Send(0, new Change(42, How.AddPace)); // never given
        sim.Send(0, new Change(42, How.RemovePace));
        sim.Step();

        Assert.Equal(
            [
                "Banner isn't a [State]: Add(id, value) gives an entity a [State] (decision 510), a [Tag] is added with Add<T>(id).",
                "Pace isn't a [Tag]: Add<T>(id) gives an entity a [Tag] (decision 510), a [State] is added with its value, Add(id, value).",
                "Reach isn't a [State] or a [Tag]: only those are added and removed in play (decision 510).",
                "SimId is Loum's own: its systems give it and take it off, never a game's handler (decision 510).",
                "No entity alive or asked for has id 42: a component is added to or removed from one (decision 510).",
                "No entity alive or asked for has id 42: a component is added to or removed from one (decision 510).",
            ],
            changer.Refused
        );
        Assert.Empty(Holders(sim));
        Assert.True(sim.World.Has<SimId>(Of(sim.World, 1)));
    }

    // Asks in its pass, which nothing may yet.
    private sealed class AddingInItsPass(SystemSetup setup) : ISystem
    {
        private readonly Spawning _spawning = setup.Spawning();

        public void Run(in Tick tick) => _spawning.Add<Asleep>(new SimId(1));
    }

    [Fact]
    public void A_change_asked_in_a_systems_pass_or_between_two_ticks_is_refused_saying_why()
    {
        using var sim = new Sim(1, Data, Beasts.Start(Data), threads: 1);
        Spawning? spawning = null;
        sim.Add(setup =>
        {
            spawning = setup.Spawning();
            return new AddingInItsPass(setup);
        });

        var between = Assert.Throws<InvalidOperationException>(() => spawning!.Remove<Pace>(new SimId(1))); // !: Add ran the factory
        var pass = Assert.Throws<InvalidOperationException>(sim.Step);

        Assert.StartsWith(
            "Nothing spawns, removes or changes an entity between two ticks (decisions 507 and 510)",
            between.Message
        );
        Assert.StartsWith(
            "A system's pass can't spawn, remove or change an entity yet (decisions 507 and 510)",
            pass.Message
        );
    }

    [Fact]
    public void Adds_and_removes_give_the_same_units_and_checksum_at_1_and_4_threads()
    {
        using var one = Played(threads: 1);
        using var four = Played(threads: 4);

        Assert.True(four.SplitPasses > 0);
        Assert.Equal([(3L, 5, false), (5L, null, true), (9L, 2, true)], Holders(one));
        Assert.Equal(Holders(one), Holders(four));
        var nest = one.World.Get<Nest>(Of(one.World, 4)); // its template's, given 9 eggs, then laying
        Assert.True(nest.Eggs >= 9, $"{nest.Eggs} eggs");
        Assert.Equal(nest, four.World.Get<Nest>(Of(four.World, 4)));
        Assert.Equal(one.Checksum(), four.Checksum());
    }

    [Fact]
    public void A_change_moves_the_checksum()
    {
        using var plain = New(out var refusing, out _);
        using var changed = New(out _, out _);

        plain.Send(0, new Change(42, How.AddAsleep)); // refused: a command sent all the same, its sequence taken
        changed.Send(0, new Change(3, How.AddAsleep)); // a tag alone, no value: the save's groups say it
        plain.Step();
        changed.Step();

        Assert.Single(refusing.Refused);
        Assert.NotEqual(plain.Checksum(), changed.Checksum());
    }

    [Fact]
    public void A_save_after_adds_and_removes_loads_with_them_and_goes_on_as_the_run_that_never_saved()
    {
        Assert.Empty(SaveKit.Continuation(Data, Played, AddSystems, After));
    }

    [Fact]
    public void A_load_gives_back_who_holds_what_and_its_ids_take_changes_after_it()
    {
        var folder = Directory.CreateTempSubdirectory("loum-state-in-play-");
        try
        {
            using var played = Played(threads: 1);
            var path = Path.Combine(folder.FullName, "a.sav");
            Save(played, path);
            using var loaded =
                Sim.Load(path, Data, SaveCheck.Strict, AddSystems, threads: 1).Sim
                ?? throw new InvalidOperationException("The save was refused.");

            Assert.Equal(Holders(played), Holders(loaded));
            Assert.Equal(played.World.Get<Nest>(Of(played.World, 4)), loaded.World.Get<Nest>(Of(loaded.World, 4)));

            foreach (var sim in (Sim[])[played, loaded])
            {
                sim.Send(0, new Change(3, How.RemovePace));
                sim.Send(0, new Change(4, How.AddPace, 6));
                sim.Step();
            }

            Assert.Equal([(4L, 6, false), (5L, null, true), (9L, 2, true)], Holders(loaded));
            Assert.Equal(Holders(played), Holders(loaded));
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
}
