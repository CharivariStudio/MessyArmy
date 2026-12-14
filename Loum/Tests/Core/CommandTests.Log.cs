using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;
using Loum.Tests.Support;
using Loum.TestSupport;

namespace Loum.Tests.Core;

/// <summary>
/// The command log (decision 414, #304): each command joins it as it runs, a rejected one too; a save holds it and the
/// commands still waiting, which a load runs on their tick; a kind no system of the loading build handles refuses the
/// save, by its name.
/// </summary>
public sealed partial class CommandTests
{
    // A system that handles pokes, or, in a build whose handler is gone, the same system handling none.
    private sealed class Optional : ISystem, ICommandHandler<Poke>
    {
        public Optional(SystemSetup setup, bool handles)
        {
            _ = setup.Rejections();
            if (handles)
                setup.Handle(this);
        }

        public void Handle(in Tick tick, in Command<Poke> command) { }

        public void Run(in Tick tick) { }
    }

    // `sim` saved to `path`, on the sim's thread, as an await wouldn't be.
    private static void Save(Sim sim, string path)
    {
        using var capture = sim.Capture();
        capture.WriteAsync(path).GetAwaiter().GetResult();
    }

    [Fact]
    public void Each_command_that_runs_joins_the_log_a_rejected_one_too()
    {
        using var sim = New(out var poking);

        sim.Send(0, new Poke(1));
        sim.Send(1, new Poke(-2)); // rejected as it runs
        sim.Step();
        sim.Step(); // none
        sim.Send(0, new Poke(3)); // waiting: not run yet

        Assert.Equal(["1: 1 0 1 1", "1: run", "2: run"], poking.Seen);
        Assert.Equal(2, CommandLogKit.Count(sim));
        sim.Step();
        Assert.Equal(3, CommandLogKit.Count(sim));
    }

    [Fact]
    public void A_command_waiting_at_a_save_runs_on_its_tick_after_the_load_stamped_as_it_was()
    {
        var folder = Directory.CreateTempSubdirectory("loum-log-");
        try
        {
            using var played = New(out var poking);
            played.Send(0, new Poke(1));
            played.Step();
            played.Send(2, new Poke(4)); // waiting at the save
            var path = Path.Combine(folder.FullName, "a.sav");
            Save(played, path);
            Poking? loadedPoking = null;
            var load = Sim.Load(path, Data, SaveCheck.Strict, s => s.Add(setup => loadedPoking = new Poking(setup)), 1);
            Assert.Null(load.Refusal);
            using var loaded = load.Sim!; // !: not refused

            played.Step();
            loaded.Step();

            Assert.Equal(["2: 2 2 1 4", "2: run"], loadedPoking!.Seen); // !: the load ran the factory
            Assert.Equal(poking.Seen[^2..], loadedPoking.Seen);
            Assert.Equal((2, 2), (CommandLogKit.Count(played), CommandLogKit.Count(loaded)));
            Assert.Equal(played.Checksum(), loaded.Checksum());
            Assert.Equal((1L, 1L), (SaveInfo.Read(path).Commands, SaveInfo.Read(path).Pending));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_log_naming_a_kind_no_system_of_the_build_handles_is_refused_with_its_name()
    {
        var folder = Directory.CreateTempSubdirectory("loum-log-");
        try
        {
            using var played = new Sim(1, Data, Beasts.Start(Data), threads: 1);
            played.Add(static setup => new Optional(setup, handles: true));
            played.Send(0, new Poke(1));
            played.Step();
            var path = Path.Combine(folder.FullName, "a.sav");
            Save(played, path);

            var load = Sim.Load(
                path,
                Data,
                SaveCheck.Strict,
                static s => s.Add(static setup => new Optional(setup, handles: false)),
                1
            );

            Assert.Equal((SaveRefusal.UnknownCommand, "poke"), (load.Refusal, load.Subject));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_load_across_a_data_edit_drops_a_waiting_command_no_system_handles_any_more_and_refuses_nothing()
    {
        // Decision 414's amendment: what a build no longer handles waits for no one; it's noted, never a refusal.
        var folder = Directory.CreateTempSubdirectory("loum-log-");
        try
        {
            var edited = GameData
                .Load(
                    [
                        (
                            "beasts.yaml",
                            Beasts.Text.Replace("start: 10, max: 100", "start: 11, max: 100", StringComparison.Ordinal)
                        ),
                    ],
                    TestSims.TestGame,
                    Path.Combine(Path.GetTempPath(), "loum-no-assets")
                )
                .Data!; // !: the edit is one value: no error
            using var played = new Sim(1, Data, Beasts.Start(Data), threads: 1);
            played.Add(static setup => new Optional(setup, handles: true));
            played.Send(0, new Poke(1));
            played.Step();
            played.Send(0, new Poke(2)); // waiting
            var path = Path.Combine(folder.FullName, "a.sav");
            Save(played, path);

            var load = Sim.Load(
                path,
                edited,
                SaveCheck.Tolerant,
                static s => s.Add(static setup => new Optional(setup, handles: false)),
                1
            );

            Assert.Null(load.Refusal);
            using var loaded = load.Sim!; // !: not refused
            Assert.Contains(new LoadNote(LoadChange.Dropped, LoadItem.Command, "poke", null, 1), load.Report);
            Assert.Equal((1L, 0), (CommandLogKit.From(loaded), CommandLogKit.Count(loaded)));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // A save of two pokes by player 0, ticks 1 and 2, sequence numbers 1 and 2, and a third waiting, then `forge` on it,
    // written to `forged`; the load of that, strict.
    private static SimLoad LoadForged(DirectoryInfo folder, Action<string, string> forge)
    {
        using var played = New(out _);
        played.Send(0, new Poke(1));
        played.Step();
        played.Send(0, new Poke(2));
        played.Step();
        played.Send(0, new Poke(3));
        var path = Path.Combine(folder.FullName, "a.sav");
        Save(played, path);
        var forged = Path.Combine(folder.FullName, "forged.sav");
        forge(path, forged);
        var load = Sim.Load(forged, Data, SaveCheck.Strict, AddPoking, threads: 1);
        load.Sim?.Dispose();
        return load;
    }

    // The save at `from` with its header changed by `edit`, its blocks as they were, written to `to`.
    private static void Reheaded(string from, string to, Func<SaveHeader, SaveHeader> edit)
    {
        Assert.Null(SaveFile.ReadHead(from, out var read));
        var bytes = File.ReadAllBytes(from);
        var blocks = bytes.AsSpan(SaveFormat.Head(read!).Length, bytes.Length - SaveFormat.Head(read!).Length - 8); // !: read
        var header = edit(read!); // !: read above
        header = header with { FileLength = SaveFormat.Head(header).Length + blocks.Length + SaveFormat.HashSize };
        var head = SaveFormat.Head(header);
        var chain = new ChainHash();
        chain.Add(head);
        chain.Add(blocks);
        var end = new byte[SaveFormat.HashSize];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(end, chain.Finish());
        File.WriteAllBytes(to, [.. head, .. blocks, .. end]);
    }

    [Fact]
    public void A_log_whose_stamps_arent_what_a_game_sends_is_refused()
    {
        // Decision 414: what the stamps say is checked against the header and against each other, as a forged file.
        var folder = Directory.CreateTempSubdirectory("loum-log-");
        try
        {
            static void Write(byte[] rows, int row, int at, long value) =>
                System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(rows.AsSpan((row * 24) + at), value);

            Assert.Null(LoadForged(folder, static (from, to) => File.Copy(from, to)).Refusal); // as saved, it loads
            foreach (
                var (what, edit) in (ReadOnlySpan<(string, Action<byte[]>)>)
                    [
                        ("a sequence number twice", static rows => Write(rows, 1, 8, 1)),
                        ("one never taken", static rows => Write(rows, 2, 8, 9)),
                        ("ticks out of order", static rows => Write(rows, 0, 0, 2)),
                        ("one that ran after the save", static rows => Write(rows, 1, 0, 3)),
                        ("a waiting one not for the next tick", static rows => Write(rows, 2, 0, 2)),
                        ("a kind the log doesn't list", static rows => rows[20] = 7),
                    ]
            )
            {
                var load = LoadForged(folder, (from, to) => SaveKit.CommandsRewritten(from, to, SaveKit.Stamps, edit));
                Assert.True(load.Refusal == SaveRefusal.BlockCorrupt, $"{what}: {load.Refusal}");
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_header_whose_log_doesnt_hold_together_is_refused_and_a_kind_no_build_lists_is_named()
    {
        var folder = Directory.CreateTempSubdirectory("loum-log-");
        try
        {
            SimLoad Edited(Func<SaveLogEntry, SaveLogEntry> edit) =>
                LoadForged(folder, (from, to) => Reheaded(from, to, h => h with { Log = edit(h.Log) }));

            Assert.Equal(SaveRefusal.HeaderCorrupt, Edited(static l => l with { From = 9 }).Refusal); // after the save
            Assert.Equal(SaveRefusal.HeaderCorrupt, Edited(static l => l with { Pending = 4 }).Refusal); // more than all
            Assert.Equal(SaveRefusal.HeaderCorrupt, Edited(static l => l with { FirstTick = 0 }).Refusal); // from 0
            Assert.Equal(SaveRefusal.HeaderCorrupt, Edited(static l => l with { LastTick = 3 }).Refusal); // after the save
            Assert.Equal(
                SaveRefusal.HeaderCorrupt,
                Edited(static l => l with { Kinds = [l.Kinds[0], l.Kinds[0]] }).Refusal // a kind twice
            );
            var renamed = Edited(static l =>
                l with
                {
                    Kinds =
                    [
                        l.Kinds[0] with
                        {
                            Layout = new SavedLayout("prod", null, 1, 4, l.Kinds[0].Layout.Fields),
                        },
                    ],
                }
            );
            Assert.Equal((SaveRefusal.UnknownCommand, "prod"), (renamed.Refusal, renamed.Subject));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    public sealed partial class Allocations
    {
        [Fact]
        public void A_tick_with_no_command_allocates_nothing_its_log_holding_commands()
        {
            using var sim = new Sim(1, Data, SimStart.Empty, threads: 1);
            sim.Add(static setup => new Counting(setup));
            for (var i = 0; i < 100; i++)
            {
                sim.Send(0, new Poke(1));
                sim.Step();
            }

            AllocationGuard.AssertNone(sim.Step, times: 1_000);
            Assert.Equal(100, CommandLogKit.Count(sim));
        }

        [Fact]
        public void Logging_a_command_allocates_only_when_the_log_grows()
        {
            // Decision 414: the stamps and each kind's rows double from 16, so 4,096 commands grow each 8 times; every
            // other tick of one command allocates nothing.
            using var sim = new Sim(1, Data, SimStart.Empty, threads: 1);
            sim.Add(static setup => new Counting(setup));
            sim.Send(0, new Poke(1)); // the queue's and the log's first room, and the JIT's first calls
            sim.Step();
            var growing = 0;
            for (var i = 0; i < 4_096; i++)
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                sim.Send(0, new Poke(1));
                sim.Step();
                if (GC.GetAllocatedBytesForCurrentThread() != before)
                    growing++;
            }

            Assert.InRange(growing, 2, 16);
            Assert.Equal(4_097, CommandLogKit.Count(sim));
        }
    }
}
