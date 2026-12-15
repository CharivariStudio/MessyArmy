using Loum;
using Loum.Core;
using Loum.Presentation;
using Loum.TestSupport;
using Messy.Cli;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Tests.Data;

namespace Messy.Tests.Presenter;

/// <summary>
/// Decision 517's cross-mode test (#385): one command script, CI's checksum script (decision 384), run through a
/// session in every way the sim runs behind one, each without queries, with queries answered at once, and with every
/// answer a frame late (<c>SimSession.DelayAnswers</c>, dev builds). Queries never change the sim, and every
/// mode runs the same ticks on the same commands, so each run's checksums must be the headless <c>run</c>'s, compared
/// by <c>checksums</c> as CI compares its builds'.
/// </summary>
public sealed class CrossModeTests : IDisposable
{
    /// <summary>
    /// The command script, CI's checksum steps' less the data folder, threads and file: a move, an edit across its way,
    /// a building placed across its way on, and three builders set to build it.
    /// </summary>
    internal const string Script =
        "--ticks 1200 --move 1 45,32.5 --at 2 --edit 40,0,1,44 rock --at 20 --place warehouse 45,41 --at 255"
        + " --build 45,41 2,3,4 --at 265";

    private const ulong Seed = 1; // the run's own when it's given none

    private static readonly string Assets = Path.Combine(GameDataFileTests.Root, "Messy", "Art");

    // Every way the sim runs behind a session (decision 517), by name: A, the sim on the presenter's thread; B, on a
    // worker (#404). A mode added here, its way of stepping a tick given, runs with no other change.
    private static readonly Mode[] Modes =
    [
        new("a", StartA, StepA, AtOnce: true),
        new("b", StartB, StepB, AtOnce: false),
    ];

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("messy-cross-mode-");

    /// <inheritdoc/>
    public void Dispose() => _folder.Delete(recursive: true);

    // A way the sim runs: its name, in its runs' files; how it starts a game's session from a seed; how a frame runs
    // one tick of it, the tick run and its snapshot taken when it returns; and whether an ask is answered in the frame
    // it's made, or by the frame after.
    private sealed record Mode(string Name, Func<ulong, int, Started> Start, Action<SimSession> Step, bool AtOnce);

    // A session started by a mode, and how to read its sim's checksum between two steps.
    private sealed record Started(SimSession Session, Func<ulong> Checksum);

    // How a run asks: not at all, or every query each frame, answered at once or (dev builds) a frame late.
    private enum Asking
    {
        None,
        AtOnce,
        Delayed,
    }

    // Mode A, as the Godot presenter starts it: Messy's game on the data's first two factions, the session on this
    // thread.
    private static Started StartA(ulong seed, int inputDelay)
    {
        var game = MessyGame.New(BakedContent.Data, seed, Factions.Goblin, Factions.Orc);
        return new Started(new SimSession(game.Sim, inputDelay: inputDelay), game.Sim.Checksum);
    }

    // Mode A's frame: the tick run on this thread, the snapshot built after it, the asks waiting answered.
    private static void StepA(SimSession session) => session.Step(1);

    // Mode B, as the Godot presenter starts it with `--worker`: the session on a worker, paused so the worker's clock
    // runs no tick but those asked; its checksum read on the worker's thread between two ticks.
    private static Started StartB(ulong seed, int inputDelay)
    {
        var game = MessyGame.New(BakedContent.Data, seed, Factions.Goblin, Factions.Orc);
        var session = new SimSession(game.Sim, inputDelay: inputDelay, thread: SimThread.Worker) { Paused = true };
        return new Started(session, () => SimWorkerKit.OnSim(session, static sim => sim.Checksum()));
    }

    // Mode B's frame, locked to a tick: the step asks the worker for it and takes what it published before, then the
    // settle waits for the worker to run it and answer the frame's asks, and takes them. A game's frames never settle:
    // the worker's own clock runs free (#402's tests).
    private static void StepB(SimSession session)
    {
        session.Step(1);
        SimWorkerKit.Settle(session);
    }

    [Fact]
    public void Every_mode_gives_the_headless_run_s_checksums_with_queries_or_without_at_once_or_late()
    {
        var script = RunCommand.Options.Parse([GameDataFileTests.Folder, .. Script.Split(' ')]);
        Assert.NotNull(script);
        var headless = InFolder("0-headless.txt"); // first by name: the one every other is compared with
        var output = new StringWriter();
        Assert.True(
            RunCommand.Run([GameDataFileTests.Folder, .. Script.Split(' '), "--checksums", headless], Assets, output)
                == 0,
            output.ToString()
        );

        List<Asking> askings = [Asking.None, Asking.AtOnce];
#if LOUM_NAMES
        askings.Add(Asking.Delayed);
#endif
        foreach (var mode in Modes)
        {
            foreach (var asking in askings)
            {
                var seen = Replay(mode, asking, script, InFolder($"{mode.Name}-{asking}.txt"));
                // The asks saw the sim as it ran: the builders on their site, each entity's entry, the site's tile.
                Assert.True(asking == Asking.None || seen > 0, $"mode {mode.Name}, {asking}: no answer seen");
            }
        }

        var compared = new StringWriter();
        var code = ChecksumsCommand.Run([_folder.FullName], compared);
        Assert.True(code == 0, compared.ToString()); // each file differing, named with the first tick it parts at
    }

    [Fact]
    public void The_script_is_the_one_every_checksum_step_of_CI_runs()
    {
        var ci = File.ReadAllLines(Path.Combine(GameDataFileTests.Root, ".forgejo", "workflows", "ci.yml"));
        var steps = 0;
        foreach (var line in ci)
        {
            if (
                line.Contains(" -- run ", StringComparison.Ordinal)
                && line.Contains("--checksums", StringComparison.Ordinal)
            )
            {
                steps++;
                Assert.Contains(Script, line, StringComparison.Ordinal);
            }
        }
        Assert.True(steps > 0, "ci.yml runs no `run --checksums`");
    }

    private string InFolder(string name) => Path.Combine(_folder.FullName, name);

    // The script's run in `mode`, asking as `asking` says, its checksums written every 100 ticks as `run --checksums`
    // writes them; how many crew members its answers held, all told.
    private static long Replay(Mode mode, Asking asking, RunCommand.Options script, string path)
    {
        var (session, checksum) = mode.Start(Seed, 0);
        using var _ = session;
#if LOUM_NAMES
        session.DelayAnswers = asking == Asking.Delayed;
#endif
        var data = BakedContent.Data;
        var snapshot = session.Snapshot;
        var positions = snapshot.Component<Position>();
        var sites = snapshot.Component<Construction>();
        using var file = new StreamWriter(path) { NewLine = "\n" };
        var waiting = new List<IAsked>();
        var seen = 0L;
        while (session.Tick < script.Ticks)
        {
            var next = session.Tick + 1;
            SendDue(session, script, positions, sites);

            if (asking != Asking.None)
            {
                Ask(session, waiting);
                for (var i = waiting.Count - 1; i >= 0; i--)
                {
                    if (waiting[i].TryRead(ref seen))
                        waiting.RemoveAt(i);
                }
                // Waiting when the mode answers a frame late, or the dev delay makes it (no more than late on a worker).
                Assert.True(
                    asking == Asking.Delayed || !mode.AtOnce ? waiting.Count > 0 : waiting.Count == 0,
                    $"mode {mode.Name}, {asking}: {waiting.Count} answers waiting before tick {next}"
                );
            }

            mode.Step(session);

            // Every answer by the next frame (decision 517), read in it before the next ask.
            foreach (var asked in waiting)
                Assert.True(asked.TryRead(ref seen), $"mode {mode.Name}: an answer not ready after tick {next}");
            waiting.Clear();
            if (session.Tick % RunCommand.ChecksumEvery == 0)
                file.WriteLine($"{session.Tick} {checksum():x16}");
        }
        return seen;
    }

    // The script's commands for the session's next tick, sent between two ticks for the tick `--at` names, as `run`
    // sends them, in its order.
    private static void SendDue(
        SimSession session,
        RunCommand.Options script,
        Channel<Position> positions,
        Channel<Construction> sites,
        Action<CommandOutcome>? onDone = null
    )
    {
        var (data, snapshot) = (BakedContent.Data, session.Snapshot);
        var placeAt = script.Place?.At ?? 1; // `run`'s own defaults
        var buildAt = script.Build?.At ?? (script.Place is not null ? placeAt + 1 : 1);
        var next = session.Tick + 1;
        if (script.Move is { } move && next == (move.At ?? 1))
            Send(new MoveUnit(IdOf(snapshot, move.Unit), move.To));
        if (script.Edit is { } edit && next == (edit.At ?? 1))
            Send(edit.Command(data));
        if (script.Place is { } place && next == placeAt)
            Send(place.Command(data));
        if (script.Build is { } build && next == buildAt)
        {
            var site = SiteAt(snapshot, positions, sites, MessyMap.Centre(build.X, build.Y));
            foreach (var unit in build.Units)
                Send(new AssignBuilder(IdOf(snapshot, unit), site));
        }

        // With a callback when one is given (#407): it changes nothing the sim does.
        void Send<T>(in T command)
            where T : unmanaged
        {
            if (onDone is null)
                session.Send(command);
            else
                session.Send(command, onDone);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void Every_mode_gives_the_same_pending_orders_orders_run_and_callbacks_frame_by_frame(int delay)
    {
        var script = RunCommand.Options.Parse([GameDataFileTests.Folder, .. Script.Split(' ')]);
        Assert.NotNull(script);
        string[]? first = null;
        foreach (var mode in Modes)
        {
            var (frames, ran, called) = Orders(mode, script, delay);
            Assert.Equal((6, 6), (ran, called)); // every order of the script, run on its tick, refused or not
            if (first is null)
                first = frames;
            else
                Assert.Equal(first, frames); // frame by frame: the first that differs, said
        }
    }

    // The script's first 300 ticks in `mode` with `delay`: a line a frame with what's pending as the frame's orders
    // are sent, its number and its order, then once the frame's tick has run what ran, what was refused and what's
    // still pending, each with the tick it runs on, and the outcomes the orders' callbacks were given (#407); and how
    // many orders ran and how many were called back, all told. Its builders are sent before tick 265, a placement sent
    // before tick 255 standing by then with a delay of 3. No restart: a dropped order's outcome is RestartTests' and
    // PendingCommandsTests'.
    private static (string[] Frames, int Ran, int Called) Orders(Mode mode, RunCommand.Options script, int delay)
    {
        using var session = mode.Start(Seed, delay).Session;
        var snapshot = session.Snapshot;
        var positions = snapshot.Component<Position>();
        var sites = snapshot.Component<Construction>();
        var frames = new List<string>();
        var called = new List<string>(); // the callbacks' outcomes, the frame's
        var (count, calledCount) = (0, 0);
        while (session.Tick < 300)
        {
            SendDue(session, script, positions, sites, outcome => called.Add(outcome.ToString()));
            var sent = Pending(session, withTicks: false);
            mode.Step(session);
            var ran = snapshot.Ran.ToArray().AsValueEnumerable().JoinToString(",");
            count += snapshot.Ran.Length;
            var refused = snapshot.Rejections.ToArray().AsValueEnumerable().Select(r => r.Sequence).JoinToString(",");
            var line = $"{session.Tick}: sent {sent}; ran {ran}; refused {refused}; pending {Pending(session, true)}";
            frames.Add($"{line}; called back {called.AsValueEnumerable().JoinToString(", ")}");
            calledCount += called.Count;
            called.Clear();
        }
        return ([.. frames], count, calledCount);
    }

    // Every kind's pending orders, each by its number and what it orders, with the tick it runs on when asked.
    private static string Pending(SimSession session, bool withTicks)
    {
        var all = new List<string>();
        Add(session.Pending<MoveUnit>());
        Add(session.Pending<SetTerrain>());
        Add(session.Pending<PlaceBuilding>());
        Add(session.Pending<AssignBuilder>());
        Add(session.Pending<RemoveBuilding>());
        return string.Join(' ', all);

        void Add<T>(ReadOnlySpan<PendingCommand<T>> pending)
            where T : unmanaged
        {
            foreach (var order in pending)
            {
                var (sequence, runsOn, command) = order;
                all.Add(withTicks ? $"{sequence}@{runsOn}:{command}" : $"{sequence}:{command}");
            }
        }
    }

    // Every query asked once a frame, as views ask them: Loum's CrewOf and EntryOf, of every entity the snapshot holds,
    // and Messy's At, of the tile the script's building stands on (#382); in a dev build, the debug views' too (#381), a
    // unit's of every entity and the map's of every route kind. A query added to Loum or Messy is asked here too.
    private static void Ask(SimSession session, List<IAsked> asked)
    {
        var snapshot = session.Snapshot;
        for (var slot = 0; slot < snapshot.Count; slot++)
        {
            var id = snapshot.IdOf(slot);
            asked.Add(new Asked<CrewMember>(session.CrewOf(id)));
            asked.Add(new Asked<MadeFrom>(session.EntryOf(id)));
#if LOUM_NAMES
            asked.Add(new Asked<RoutePoint>(session.RouteOf(id)));
            asked.Add(new Asked<ChainPoint>(session.ChainOf(id)));
            asked.Add(new Asked<bool>(session.ReachOf(id)));
            asked.Add(new Asked<MapBox>(session.BoxOf(id)));
#endif
        }
        asked.Add(new Asked<OnTile>(session.At(45, 41)));
        asked.Add(new Asked<byte>(session.TilesOf())); // the map's grid and objects, and a ghost's question (#383)
        asked.Add(new Asked<MapPlacement>(session.PlacedOf()));
        asked.Add(
            new Asked<PlaceTile>(
                session.Ask<CanPlace, PlaceTile>(CanPlace.Of(BakedContent.Data, Buildings.Warehouse, 45, 41))
            )
        );
#if LOUM_NAMES
        for (var kind = 0; kind < session.Map.RouteKinds.Count; kind++)
        {
            asked.Add(new Asked<TileCost>(session.CostsOf(kind)));
            asked.Add(new Asked<MapLeaf>(session.PiecesOf(kind)));
            asked.Add(new Asked<MapPortal>(session.PortalsOf(kind)));
        }
#endif
    }

    // The entity whose id is `value`, found by its slot as a presenter finds it.
    internal static SimId IdOf(Snapshot snapshot, long value)
    {
        for (var slot = 0; slot < snapshot.Count; slot++)
        {
            if (snapshot.IdOf(slot).Value == value)
                return snapshot.IdOf(slot);
        }
        throw new InvalidOperationException($"No entity {value} in the snapshot.");
    }

    // The site under construction standing on `at`, as `--build` finds it.
    internal static SimId SiteAt(
        Snapshot snapshot,
        Channel<Position> positions,
        Channel<Construction> sites,
        Position at
    )
    {
        for (var slot = 0; slot < snapshot.Count; slot++)
        {
            if (sites.Has(slot) && positions.Has(slot) && positions.Current(slot) == at)
                return snapshot.IdOf(slot);
        }
        throw new InvalidOperationException($"No site under construction at {at}.");
    }

    // An ask kept until its answer is read.
    private interface IAsked
    {
        // Adds its answer's items to `seen` once it's ready: false while it waits.
        bool TryRead(ref long seen);
    }

    private sealed class Asked<T>(QueryHandle<T> handle) : IAsked
        where T : unmanaged
    {
        public bool TryRead(ref long seen)
        {
            if (!handle.TryGet(out var answer))
                return false;
            seen += answer.Length;
            return true;
        }
    }
}
