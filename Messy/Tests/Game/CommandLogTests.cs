using Loum.Authoring;
using Loum.Core;
using Loum.Presentation;
using Loum.TestSupport;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>
/// The command log (decision 414, #304) on Messy's real data: every command that ran, rejected ones among them, and
/// those waiting, in the save; a replay of the save from its seed, its start and its log ends on its checksum; a plain
/// load keeps the history, a hot reload on the same data too, and one across a data edit starts it again at its tick
/// (decision 414's amendment); every load runs what was waiting on its tick.
/// </summary>
public sealed class CommandLogTests
{
    private static GameData Data => GameDataFileTests.Data;

    private static readonly HashSet<Id<FactionEntry>> Picks = [Data.Id(Factions.Goblin), Data.Id(Factions.Orc)];

    private static readonly Action<Sim> AddSystems = static sim => MessySystems.Add(sim, Data);

    // The real data with a trait no one uses: a data edit a load matches across, the routes as they were. Made when a
    // test asks, so the others don't pay for it.
    private static readonly Lazy<GameData> Edited = new(static () =>
        GameDataFileTests.Edited(
            "traits.yaml",
            static text =>
                text.Replace(
                    "    cheerful:",
                    "    reloaded: { look: { name: R, description: \"\" } }\n    cheerful:",
                    StringComparison.Ordinal
                )
        )
    );

    private static GameData TraitAdded => Edited.Value;

    private static readonly Action<Sim> AddEditedSystems = static sim => MessySystems.Add(sim, TraitAdded);

    // `save dump`'s lines of the save at `path` from its command log on, each without its line end.
    private static string[] Dump(string path)
    {
        using var text = new StringWriter();
        Assert.Equal(0, SaveCommand.Run(["dump", path], text, TextWriter.Null));
        return
        [
            .. text.ToString()
                .Split('\n')
                .AsValueEnumerable()
                .Select(static line => line.TrimEnd('\r'))
                .SkipWhile(static line => !line.StartsWith("history from", StringComparison.Ordinal)),
        ];
    }

    // Messy's start on its real data at that many threads, split from 2 rows a worker past one.
    private static Sim New(int threads)
    {
        var sim = SimColumns.NewSplit(1, Data, MessyStart.Of(Data, Picks), threads, rowsPerWorker: 2);
        AddSystems(sim);
        return sim;
    }

    // What's rejected, as a watcher reads it.
    private sealed class Rejections(WatchSetup setup) : IWatcher
    {
        private readonly WatchReader<CommandRejected> _rejected = setup.Events<CommandRejected>();

        public List<CommandRejected> Seen { get; } = [];

        public void Watch(in Tick tick) => Seen.AddRange(_rejected.Read());
    }

    // The game CI plays (decision 384), as far as `ticks`: a move, a wall across its way, a warehouse placed and three
    // builders sent to it, by two players, with a move off the map and an order for a site that isn't one, rejected.
    private static Sim Played(int threads, int ticks, out Orders orders, out List<CommandRejected> rejected)
    {
        var sim = New(threads);
        Rejections? watched = null;
        sim.Watch(setup => watched = new Rejections(setup));
        rejected = watched!.Seen; // !: Watch ran the factory
        orders = new Orders(MovementTests.Ids(sim));
        orders.Play(sim, 0, ticks);
        return sim;
    }

    private static Sim Played(int threads, int ticks, out Orders orders) => Played(threads, ticks, out orders, out _);

    // The game's orders, each sent before its tick, its units by their place in the start, from 1.
    private sealed class Orders(List<SimId> start)
    {
        private SimId _site; // the warehouse's, given as it's placed

        public SimId this[int unit] => start[unit - 1];

        // Ticks `from` + 1 to `to`.
        public void Play(Sim sim, long from, long to)
        {
            for (var tick = from + 1; tick <= to; tick++)
            {
                Send(sim, tick);
                sim.Step();
            }
        }

        private void Send(Sim sim, long tick)
        {
            switch (tick)
            {
                case 2:
                    sim.Send(0, new MoveUnit(this[1], new Position(45_000, 32_500)));
                    sim.Send(1, new MoveUnit(this[2], new Position(-1, 0))); // off the map: rejected
                    break;
                case 20:
                    sim.Send(0, SetTerrain.Of(Data, Terrains.Rock, 40, 0, 1, 44));
                    break;
                case 255:
                    _site = SimUnits.Next(sim);
                    sim.Send(1, PlaceBuilding.Of(Data, Buildings.Warehouse, 45, 41));
                    break;
                case 265:
                    foreach (var unit in (ReadOnlySpan<int>)[2, 3, 4])
                        sim.Send(0, new AssignBuilder(this[unit], _site));
                    sim.Send(1, new AssignBuilder(this[5], this[6])); // no site: rejected
                    break;
                case 400:
                    sim.Send(1, new MoveUnit(this[5], new Position(30_500, 30_500)));
                    break;
            }
        }
    }

    private static string Saved(Sim sim, DirectoryInfo folder, string name)
    {
        var path = Path.Combine(folder.FullName, name);
        using var capture = sim.Capture();
        capture.WriteAsync(path).GetAwaiter().GetResult(); // on the sim's thread, as an await wouldn't be
        return path;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_game_saved_replays_from_its_log_to_the_saves_checksum(int threads)
    {
        var folder = Directory.CreateTempSubdirectory("messy-replay-");
        try
        {
            using var sim = Played(threads, 450, out var orders, out var rejected);
            sim.Send(0, new MoveUnit(orders[1], new Position(20_500, 20_500))); // waiting at the save
            var path = Saved(sim, folder, "a.sav");

            var replay = Sim.Replay(path, Data, AddSystems, threads, rowsPerWorker: 2, pathWorkers: threads - 1);

            Assert.Equal(2, rejected.Count); // the move off the map and the order for no site, logged all the same
            Assert.Equal((null, null), (replay.Refusal, replay.PartedAt));
            Assert.Equal((450L, sim.Checksum(), 10L), (replay.Tick, replay.Checksum, replay.Commands));
            Assert.True(replay.Matches);
            var info = SaveInfo.Read(path);
            Assert.Equal(
                (0L, 9L, 1L, 2L, 400L),
                (info.HistoryFrom, info.Commands, info.Pending, info.FirstCommandTick, info.LastCommandTick)
            );
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_game_saved_under_an_input_delay_replays_to_its_checksum_the_relays_commands_dropped()
    {
        // Decision 517, #384: what the relay handed over is logged at the tick it ran, with the number Send returned;
        // what it still keeps at the save is the session's, not the game's, so the save and its replay leave it out.
        var folder = Directory.CreateTempSubdirectory("messy-replay-");
        try
        {
            using var sim = New(threads: 1);
            var units = MovementTests.Ids(sim);
            var relay = new CommandRelay(sim, inputDelay: 3);
            for (var tick = 1; tick <= 40; tick++)
            {
                if (tick is 2 or 30)
                    relay.Send(0, new MoveUnit(units[tick == 2 ? 0 : 1], new Position(20_500 + tick, 20_500)));
                relay.Deliver();
                sim.Step();
            }
            relay.Send(0, new MoveUnit(units[2], new Position(30_500, 30_500))); // kept at the save, dropped
            var path = Saved(sim, folder, "a.sav");

            var replay = Sim.Replay(path, Data, AddSystems, threads: 1, rowsPerWorker: 2, pathWorkers: 0);

            Assert.Equal((null, null), (replay.Refusal, replay.PartedAt));
            Assert.Equal((40L, sim.Checksum(), 2L), (replay.Tick, replay.Checksum, replay.Commands));
            Assert.True(replay.Matches);
            var info = SaveInfo.Read(path);
            Assert.Equal((2L, 0L, 5L, 33L), (info.Commands, info.Pending, info.FirstCommandTick, info.LastCommandTick));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_replay_of_a_log_changed_ends_on_another_checksum()
    {
        // The log is what a replay sends: one command of it changed, the replay ends elsewhere, and says where.
        var folder = Directory.CreateTempSubdirectory("messy-replay-");
        try
        {
            using var sim = Played(1, 300, out _);
            var path = Saved(sim, folder, "a.sav");
            var forged = Path.Combine(folder.FullName, "forged.sav");
            SaveKit.CommandsRewritten(path, forged, "move_unit", static rows => rows[8] ^= 1); // the first move's To.X

            var replay = Sim.Replay(forged, Data, AddSystems, threads: 1, rowsPerWorker: 2, pathWorkers: 0);

            Assert.Equal((null, null, 300L), (replay.Refusal, replay.PartedAt, replay.Tick));
            Assert.False(replay.Matches);
            Assert.NotEqual(replay.Saved, replay.Checksum);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_load_then_a_save_keeps_the_history_so_the_second_save_replays_from_tick_0()
    {
        var folder = Directory.CreateTempSubdirectory("messy-replay-");
        try
        {
            using var sim = Played(1, 260, out var orders);
            var load = Sim.Load(Saved(sim, folder, "first.sav"), Data, SaveCheck.Strict, AddSystems, threads: 1);
            Assert.Null(load.Refusal);
            using var loaded = load.Sim!; // !: not refused
            orders.Play(loaded, 260, 450);
            var second = Saved(loaded, folder, "second.sav");

            var replay = Sim.Replay(second, Data, AddSystems, threads: 1, rowsPerWorker: 2, pathWorkers: 0);

            Assert.Equal((4, 9), (CommandLogKit.Count(sim), CommandLogKit.Count(loaded)));
            Assert.True(replay.Matches, $"{replay.Refusal} {replay.PartedAt} {replay.Checksum:x16} {replay.Saved:x16}");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_save_from_before_the_log_starts_its_history_at_its_load_and_a_replay_refuses_it()
    {
        var folder = Directory.CreateTempSubdirectory("messy-replay-");
        try
        {
            using var sim = Played(1, 260, out var orders);
            var older = Path.Combine(folder.FullName, "older.sav");
            SaveKit.BeforeCommandLog(Saved(sim, folder, "a.sav"), older);
            var load = Sim.Load(older, Data, SaveCheck.Tolerant, AddSystems, threads: 1); // another build: tolerant
            Assert.Null(load.Refusal);
            using var loaded = load.Sim!; // !: not refused
            Assert.Equal((260L, 0), (CommandLogKit.From(loaded), CommandLogKit.Count(loaded)));
            orders.Play(loaded, 260, 300);
            var again = Saved(loaded, folder, "again.sav");

            var replay = Sim.Replay(again, Data, AddSystems, threads: 1, rowsPerWorker: 2, pathWorkers: 0);

            Assert.Equal((5, 260L), (SaveInfo.Read(older).Format, SaveInfo.Read(again).HistoryFrom));
            Assert.Equal(4L, SaveInfo.Read(again).Commands); // tick 265's, from the load on
            Assert.Equal((SaveRefusal.NoHistory, "260"), (replay.Refusal, replay.Subject));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_move_waiting_at_a_save_runs_on_its_tick_after_the_load_as_in_the_run_that_never_saved()
    {
        // Decision 414: sent after the last tick, for the next, it's saved with the log and put back waiting, stamped as it
        // was; a load that forgot it would part from the run that never saved on that tick.
        Assert.Empty(
            SaveKit.Continuation(
                Data,
                static threads =>
                {
                    var sim = Played(threads, 300, out var orders);
                    sim.Send(0, new MoveUnit(orders[3], new Position(20_500, 40_500)));
                    sim.Send(1, new MoveUnit(orders[4], new Position(-1, 0))); // rejected on its tick
                    return sim;
                },
                AddSystems,
                40
            )
        );
    }

#if LOUM_NAMES
    [Fact]
    public void A_hot_reload_keeps_the_history_and_what_was_waiting()
    {
        // Decision 422's reload saves and loads in memory: the history kept, so the reloaded sim's save still replays.
        var folder = Directory.CreateTempSubdirectory("messy-replay-");
        try
        {
            using var sim = Played(1, 270, out var orders);
            sim.Send(0, new MoveUnit(orders[1], new Position(20_500, 20_500)));
            var load = sim.Reload(Data, AddSystems);
            Assert.Null(load.Refusal);
            using var reloaded = load.Sim!; // !: not refused
            sim.Step();
            reloaded.Step();
            Assert.Equal(sim.Checksum(), reloaded.Checksum()); // what was waiting ran on its tick in both
            orders.Play(reloaded, 271, 420);
            var path = Saved(reloaded, folder, "reloaded.sav");

            var replay = Sim.Replay(path, Data, AddSystems, threads: 1, rowsPerWorker: 2, pathWorkers: 0);

            Assert.Equal(
                (0L, 9, 10),
                (CommandLogKit.From(reloaded), CommandLogKit.Count(sim), CommandLogKit.Count(reloaded))
            );
            Assert.True(replay.Matches, $"{replay.Refusal} {replay.PartedAt} {replay.Checksum:x16} {replay.Saved:x16}");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_hot_reload_across_a_data_edit_starts_the_history_again_at_its_tick()
    {
        // Decision 414's amendment: the commands before it ran under data the next save no longer names.
        var folder = Directory.CreateTempSubdirectory("messy-replay-");
        try
        {
            using var sim = Played(1, 270, out var orders);
            sim.Send(0, new MoveUnit(orders[1], new Position(20_500, 20_500))); // waiting: kept, run on its tick
            var load = sim.Reload(TraitAdded, AddEditedSystems);
            Assert.Null(load.Refusal);
            using var reloaded = load.Sim!; // !: not refused
            Assert.Equal((270L, 0), (CommandLogKit.From(reloaded), CommandLogKit.Count(reloaded)));
            orders.Play(reloaded, 270, 420);
            var path = Saved(reloaded, folder, "reloaded.sav");

            var replay = Sim.Replay(path, TraitAdded, AddEditedSystems, threads: 1, rowsPerWorker: 2, pathWorkers: 0);

            Assert.Equal(2, CommandLogKit.Count(reloaded)); // the move waiting at the reload, and tick 400's
            Assert.Equal((SaveRefusal.NoHistory, "270"), (replay.Refusal, replay.Subject));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
#endif

    [Fact]
    public void A_load_across_a_data_edit_starts_the_history_again_at_its_tick_and_its_save_replays_no_history()
    {
        // Decision 414's amendment: a matching load reads no command that ran, only those waiting, which run on their tick.
        var folder = Directory.CreateTempSubdirectory("messy-replay-");
        try
        {
            using var sim = Played(1, 260, out var orders);
            // Waiting: a move, its kind with rows that ran before it, and an edit, its kind after one only ran.
            sim.Send(0, new MoveUnit(orders[1], new Position(20_500, 20_500)));
            sim.Send(0, SetTerrain.Of(Data, Terrains.Rock, 10, 10, 2, 2));
            var first = Saved(sim, folder, "first.sav");
            var load = Sim.Load(first, TraitAdded, SaveCheck.Tolerant, AddEditedSystems, threads: 1);
            Assert.Null(load.Refusal);
            using var loaded = load.Sim!; // !: not refused
            Assert.Equal((260L, 0), (CommandLogKit.From(loaded), CommandLogKit.Count(loaded)));
            orders.Play(loaded, 260, 300);
            var second = Saved(loaded, folder, "second.sav");

            var replay = Sim.Replay(second, TraitAdded, AddEditedSystems, threads: 1, rowsPerWorker: 2, pathWorkers: 0);

            var info = SaveInfo.Read(second);
            Assert.Equal((260L, 6L, 261L), (info.HistoryFrom, info.Commands, info.FirstCommandTick)); // the two waiting, then tick 265's four
            var dumped = Dump(second);
            Assert.Contains("  tick 261, player 0, #3, move_unit: Unit.Value=1 To.X=20500 To.Y=20500", dumped);
            Assert.Contains(
                "  tick 261, player 0, #4, set_terrain: X=10 Y=10 Width=2 Height=2 Terrain=terrains.rock",
                dumped
            );
            Assert.Equal((SaveRefusal.NoHistory, "260"), (replay.Refusal, replay.Subject));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_plain_load_keeps_the_history_from_tick_0()
    {
        var folder = Directory.CreateTempSubdirectory("messy-replay-");
        try
        {
            using var sim = Played(1, 260, out _);
            var load = Sim.Load(Saved(sim, folder, "a.sav"), Data, SaveCheck.Tolerant, AddSystems, threads: 1); // the same: strict

            Assert.Null(load.Refusal);
            using var loaded = load.Sim!; // !: not refused
            Assert.Equal((0L, 4), (CommandLogKit.From(loaded), CommandLogKit.Count(loaded)));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_matching_load_drops_a_waiting_command_of_a_kind_the_build_lacks_and_a_plain_load_refuses_the_save()
    {
        // Decision 414's amendment: a command renamed or removed by an update never refuses a load across it; a load of the
        // same build and data meets one only in a forged file.
        var folder = Directory.CreateTempSubdirectory("messy-replay-");
        try
        {
            using var sim = Played(1, 260, out var orders);
            sim.Send(0, new MoveUnit(orders[1], new Position(20_500, 20_500))); // waiting
            var renamed = Path.Combine(folder.FullName, "renamed.sav");
            SaveKit.CommandRenamed(Saved(sim, folder, "a.sav"), renamed, "move_unit", "walk_to");

            var plain = Sim.Load(renamed, Data, SaveCheck.Strict, AddSystems, threads: 1);
            var matching = Sim.Load(renamed, TraitAdded, SaveCheck.Tolerant, AddEditedSystems, threads: 1);

            Assert.Equal((SaveRefusal.UnknownCommand, "walk_to"), (plain.Refusal, plain.Subject));
            Assert.Null(matching.Refusal);
            using var loaded = matching.Sim!; // !: not refused
            Assert.Contains(new LoadNote(LoadChange.Dropped, LoadItem.Command, "walk_to", null, 1), matching.Report);
            loaded.Step();
            Assert.Equal((260L, 0), (CommandLogKit.From(loaded), CommandLogKit.Count(loaded))); // nothing waited to run
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_save_dump_says_each_command_by_its_kind_and_fields_a_ref_by_its_key()
    {
        var folder = Directory.CreateTempSubdirectory("messy-replay-");
        try
        {
            using var sim = Played(1, 270, out var orders);
            sim.Send(1, new RemoveBuilding(orders[6])); // no building: rejected
            sim.Send(1, new Unassign(orders[2]));
            sim.Step();
            sim.Send(0, new MoveUnit(orders[1], new Position(20_500, 20_500))); // waiting
            var path = Saved(sim, folder, "a.sav");

            var log = Dump(path);

            Assert.Equal(["history from tick 0", "start 2", "  units.goblin: 3", "  units.orc: 3"], log[..4]);
            Assert.Contains("commands 10, 1 waiting", log);
            Assert.Contains("  tick 2, player 0, #1, move_unit: Unit.Value=1 To.X=45000 To.Y=32500", log);
            Assert.Contains("  tick 2, player 1, #1, move_unit: Unit.Value=2 To.X=-1 To.Y=0", log);
            Assert.Contains(
                "  tick 20, player 0, #2, set_terrain: X=40 Y=0 Width=1 Height=44 Terrain=terrains.rock",
                log
            );
            Assert.Contains("  tick 255, player 1, #2, place_building: Building=buildings.warehouse X=45 Y=41", log);
            Assert.Contains("  tick 265, player 0, #3, assign_builder: Unit.Value=2 Site.Value=7", log);
            Assert.Contains("  tick 271, player 1, #4, remove_building: Building.Value=6", log);
            Assert.Contains("  tick 271, player 1, #5, unassign: Unit.Value=2", log);
            Assert.Contains("  tick 272, player 0, #6, move_unit, waiting: Unit.Value=1 To.X=20500 To.Y=20500", log);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
