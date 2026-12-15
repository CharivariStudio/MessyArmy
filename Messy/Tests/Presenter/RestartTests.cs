using Loum.Authoring;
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
/// Messy's game restarted behind its session (#403, decisions B3-1 to B3-3), in both modes: as a new game, from a save
/// and by a hot reload (dev builds), the session then shows what a new session on the same sim would, its map's facts
/// and every channel's values by entity; every slot of the game before is emptied, listed changed; the restart is said
/// for one frame. And the same game after: a restart to the script's seed, then CI's checksum script, gives the
/// headless run's checksums.
/// </summary>
public sealed class RestartTests : IDisposable
{
    private static readonly string Assets = Path.Combine(GameDataFileTests.Root, "Messy", "Art");

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("messy-restart-");

    /// <summary>Both modes: the sim on the caller's thread, and on a worker.</summary>
    public static TheoryData<SimThread> Threads => [SimThread.Caller, SimThread.Worker];

    /// <inheritdoc/>
    public void Dispose() => _folder.Delete(recursive: true);

    private string InFolder(string name) => Path.Combine(_folder.FullName, name);

    private static GameData Data => BakedContent.Data;

    // A new game of the data's first two factions, as the Godot presenter makes it.
    private static Sim New(ulong seed) => MessyGame.New(Data, seed, Factions.Goblin, Factions.Orc).Sim;

    // A session on `sim`, its worker's clock paused: the test steps it.
    private static SimSession Session(Sim sim, SimThread thread)
    {
        var session = new SimSession(sim, thread: thread);
        if (thread == SimThread.Worker)
            session.Paused = true;
        return session;
    }

    // A frame: a step asking `ticks`, then, with the sim on a worker, everything it was handed carried out and taken.
    private static void Frame(SimSession session, int ticks = 0)
    {
        session.Step(ticks);
        SimWorkerKit.Settle(session);
    }

    // `path` loaded strictly, Messy's systems added.
    private static SimLoad Load(string path) =>
        Sim.Load(path, Data, SaveCheck.Strict, static sim => MessySystems.Add(sim, Data), threads: 1);

    // A game of `seed` played 30 ticks, saved to `path` on its thread.
    private static void Saved(ulong seed, string path)
    {
        using var sim = New(seed);
        for (var tick = 0; tick < 30; tick++)
            sim.Step();
        using var capture = sim.Capture();
        capture.WriteAsync(path).GetAwaiter().GetResult();
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void A_new_game_shows_what_a_new_session_on_it_would(SimThread thread)
    {
        using var session = Session(New(1), thread);
        var watched = Watch(session);
        Frame(session, 3);
        var (looks, map, before) = (session.Looks, session.Map, session.Snapshot.Count);

        session.Restart(_ => New(2));
        Frame(session);

        using var fresh = Session(New(2), SimThread.Caller);
        Shows(fresh, session, watched, before);
        Assert.NotSame(looks, session.Looks);
        Assert.NotSame(map, session.Map);
        Said(session);
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void A_load_shows_what_a_new_session_on_the_save_would(SimThread thread)
    {
        var path = InFolder("saved.sav");
        Saved(3, path);
        using var session = Session(New(1), thread);
        var watched = Watch(session);
        Frame(session, 3);
        var before = session.Snapshot.Count;

        session.Restart(_ => Load(path));
        Frame(session);

        using var fresh = Session(Load(path).Sim!, SimThread.Caller); // !: the same file loaded
        Assert.Null(session.LastRestart);
        Assert.Equal(30, session.Tick);
        Shows(fresh, session, watched, before);
        Said(session);
    }

#if LOUM_NAMES
    [Theory]
    [MemberData(nameof(Threads))]
    public void A_hot_reload_shows_what_a_new_session_on_the_reloaded_sim_would(SimThread thread)
    {
        using var session = Session(New(1), thread);
        var watched = Watch(session);
        for (var frame = 0; frame < 20; frame++)
            Frame(session, 1);
        var before = session.Snapshot.Count;
        using var twin = New(1);
        for (var tick = 0; tick < 20; tick++)
            twin.Step();

        session.Restart(old => old.Reload(Data, static sim => MessySystems.Add(sim, Data)));
        Frame(session);

        using var fresh = Session(
            twin.Reload(Data, static sim => MessySystems.Add(sim, Data)).Sim!, // !: the same game, reloaded
            SimThread.Caller
        );
        Assert.Null(session.LastRestart);
        Assert.Equal(20, session.Tick);
        Shows(fresh, session, watched, before);
        Said(session);
    }
#endif

    [Theory]
    [MemberData(nameof(Threads))]
    public void A_broken_save_restarts_nothing_and_says_why(SimThread thread)
    {
        var path = InFolder("broken.sav");
        File.WriteAllText(path, "not a save");
        using var session = Session(New(1), thread);
        var map = session.Map;
        Frame(session, 1);

        session.Restart(_ => Load(path));
        Frame(session);
        var restarted = session.Snapshot.Restarted;
        Frame(session, 1);

        Assert.StartsWith("refused, ", session.LastRestart, StringComparison.Ordinal);
        Assert.False(restarted);
        Assert.Same(map, session.Map);
        Assert.Equal(2, session.Tick); // the game runs on
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void A_restart_to_the_script_s_seed_then_the_script_gives_the_headless_run_s_checksums(SimThread thread)
    {
        var args = CrossModeTests.Script.Split(' ');
        var script = RunCommand.Options.Parse([GameDataFileTests.Folder, .. args]);
        Assert.NotNull(script);
        var output = new StringWriter();
        Assert.True(
            RunCommand.Run(
                [GameDataFileTests.Folder, .. args, "--checksums", InFolder("0-headless.txt")],
                Assets,
                output
            ) == 0,
            output.ToString()
        );
        using var session = Session(New(5), thread);
        for (var frame = 0; frame < 30; frame++)
            Frame(session, 1);
        session.Send(new MoveUnit(session.Snapshot.IdOf(0), MessyMap.Centre(40, 30))); // goes with the game before

        session.Restart(_ => New(1)); // the script's seed, as `run` plays it given none
        Frame(session);
        Replay(session, script, InFolder($"{thread}-restarted.txt"));

        var compared = new StringWriter();
        Assert.True(ChecksumsCommand.Run([_folder.FullName], compared) == 0, compared.ToString());
    }

    // The channels a view takes as it starts, kept across the restart.
    private static Watched Watch(SimSession session) =>
        new(session.Snapshot.Templates, session.Snapshot.Component<Position>(), session.Snapshot.Component<Mobile>());

    // What `restarted` shows is what `fresh`, a new session on the same game, shows: the map's facts, and each
    // channel's values by entity. Every slot below `before`, the game before's, is in the channels' change lists with
    // no value.
    private static void Shows(SimSession fresh, SimSession restarted, Watched watched, int before)
    {
        Assert.True(restarted.Snapshot.Restarted);
        Facts(fresh.Map, restarted.Map);
        Assert.Equal(fresh.Looks.Count, restarted.Looks.Count);
        var snapshot = restarted.Snapshot;
        var theirs = fresh.Snapshot;
        Assert.Equal(before + theirs.Count, snapshot.Count);
        Values(theirs.Templates, theirs, watched.Templates, snapshot, before);
        Values(theirs.Component<Position>(), theirs, watched.Positions, snapshot, before);
        Values(theirs.Component<Mobile>(), theirs, watched.Mobiles, snapshot, before);
    }

    private static void Facts(MapFacts expected, MapFacts actual)
    {
        Assert.Equal(
            (expected.Width, expected.Height, expected.SubTiles, expected.Walker, expected.ReadOnly),
            (actual.Width, actual.Height, actual.SubTiles, actual.Walker, actual.ReadOnly)
        );
        Assert.Equal(expected.Terrains, actual.Terrains);
        Assert.Equal(expected.Kinds, actual.Kinds);
        Assert.Equal(expected.RouteKinds, actual.RouteKinds);
    }

    private static void Values<T>(Channel<T> expected, Snapshot theirs, Channel<T> actual, Snapshot ours, int before)
        where T : unmanaged, IEquatable<T>
    {
        var changed = actual.Changed.ToArray();
        for (var slot = 0; slot < before; slot++)
        {
            Assert.False(actual.Has(slot));
            Assert.Equal(default, ours.IdOf(slot));
        }
        for (var slot = 0; slot < theirs.Count; slot++)
        {
            var at = ours.SlotOf(theirs.IdOf(slot));
            Assert.True(at >= before, $"{theirs.IdOf(slot)} isn't in a slot after the game before's");
            Assert.Equal(expected.Has(slot), actual.Has(at));
            if (expected.Has(slot))
            {
                Assert.Equal(expected.Current(slot), actual.Current(at));
                Assert.Contains(at, changed);
            }
        }
    }

    // The restart is said for one frame only.
    private static void Said(SimSession session)
    {
        Frame(session);
        Assert.False(session.Snapshot.Restarted);
        Assert.False(session.Restarting);
    }

    // CI's checksum script played on `session`, a tick a frame, settled, its checksums written every 100 ticks as
    // `run --checksums` writes them.
    private static void Replay(SimSession session, RunCommand.Options script, string path)
    {
        var snapshot = session.Snapshot;
        var positions = snapshot.Component<Position>();
        var sites = snapshot.Component<Construction>();
        using var file = new StreamWriter(path) { NewLine = "\n" };
        var placeAt = script.Place?.At ?? 1; // `run`'s own defaults
        var buildAt = script.Build?.At ?? (script.Place is not null ? placeAt + 1 : 1);
        while (session.Tick < script.Ticks)
        {
            var next = session.Tick + 1; // settled: its next tick is the one a command sent now runs on
            if (script.Move is { } move && next == (move.At ?? 1))
                session.Send(new MoveUnit(CrossModeTests.IdOf(snapshot, move.Unit), move.To));
            if (script.Edit is { } edit && next == (edit.At ?? 1))
                session.Send(edit.Command(Data));
            if (script.Place is { } place && next == placeAt)
                session.Send(place.Command(Data));
            if (script.Build is { } build && next == buildAt)
            {
                var site = CrossModeTests.SiteAt(snapshot, positions, sites, MessyMap.Centre(build.X, build.Y));
                foreach (var unit in build.Units)
                    session.Send(new AssignBuilder(CrossModeTests.IdOf(snapshot, unit), site));
            }
            Frame(session, 1);
            if (session.Tick % RunCommand.ChecksumEvery == 0)
                file.WriteLine($"{session.Tick} {SimWorkerKit.OnSim(session, sim => sim.Checksum()):x16}");
        }
    }

    private sealed record Watched(Channel<int> Templates, Channel<Position> Positions, Channel<Mobile> Mobiles);
}
