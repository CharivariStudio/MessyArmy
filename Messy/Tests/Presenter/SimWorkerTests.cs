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
/// Messy's game with its sim on a worker (decision 517 as amended, mode B, #402): CI's checksum script played through
/// a worker session, paused and stepped a tick a frame then settled, gives the headless run's checksums, with every
/// query asked each frame or none; and a session disposed while its walkers' routes are searched ends cleanly.
/// <c>CrossModeTests</c> takes mode B among its modes with the host's (#404).
/// </summary>
public sealed class SimWorkerTests : IDisposable
{
    private const ulong Seed = 1; // the run's own when it's given none

    private static readonly string Assets = Path.Combine(GameDataFileTests.Root, "Messy", "Art");

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("messy-sim-worker-");

    /// <inheritdoc/>
    public void Dispose() => _folder.Delete(recursive: true);

    private string InFolder(string name) => Path.Combine(_folder.FullName, name);

    [Fact]
    public void The_checksum_script_on_a_worker_gives_the_headless_run_s_checksums_asking_or_not()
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

        Replay(script, asking: false, InFolder("b-none.txt"));
        var seen = Replay(script, asking: true, InFolder("b-asking.txt"));

        Assert.True(seen > 0, "No answer seen.");
        var compared = new StringWriter();
        Assert.True(ChecksumsCommand.Run([_folder.FullName], compared) == 0, compared.ToString());
    }

    [Fact]
    public void A_worker_session_disposed_while_its_walkers_routes_are_searched_ends_cleanly()
    {
        var game = MessyGame.New(BakedContent.Data, Seed, Factions.Goblin, Factions.Orc);
        var session = new SimSession(game.Sim, thread: SimThread.Worker) { Paused = true };
        var snapshot = session.Snapshot;
        session.Step(0);
        for (var slot = 0; slot < snapshot.Count; slot++)
            session.Send(new MoveUnit(snapshot.IdOf(slot), MessyMap.Centre(40 + slot % 8, 30)));
        session.Step(1); // the moves run, their searches asked of the path workers, a tick or two away
        var thread = SimWorkerKit.WorkerThread(session)!; // !: started by the first step

        session.Dispose();

        Assert.False(thread.IsAlive);
        Assert.Throws<ObjectDisposedException>(() => game.Sim.Checksum());
    }

    // The script's run on a worker, a tick asked and settled each frame, its checksums written every 100 ticks as
    // `run --checksums` writes them; how many items its answers held, all told, when it asks.
    private static long Replay(RunCommand.Options script, bool asking, string path)
    {
        var data = BakedContent.Data;
        var game = MessyGame.New(data, Seed, Factions.Goblin, Factions.Orc);
        using var session = new SimSession(game.Sim, thread: SimThread.Worker) { Paused = true };
        var snapshot = session.Snapshot;
        var positions = snapshot.Component<Position>();
        var sites = snapshot.Component<Construction>();
        using var file = new StreamWriter(path) { NewLine = "\n" };
        var seen = 0L;
        var placeAt = script.Place?.At ?? 1; // `run`'s own defaults
        var buildAt = script.Build?.At ?? (script.Place is not null ? placeAt + 1 : 1);
        while (session.Tick < script.Ticks)
        {
            var next = session.Tick + 1; // the worker settled: its next tick is the one a command sent now runs on
            if (script.Move is { } move && next == (move.At ?? 1))
                session.Send(new MoveUnit(IdOf(snapshot, move.Unit), move.To));
            if (script.Edit is { } edit && next == (edit.At ?? 1))
                session.Send(edit.Command(data));
            if (script.Place is { } place && next == placeAt)
                session.Send(place.Command(data));
            if (script.Build is { } build && next == buildAt)
            {
                var site = SiteAt(snapshot, positions, sites, MessyMap.Centre(build.X, build.Y));
                foreach (var unit in build.Units)
                    session.Send(new AssignBuilder(IdOf(snapshot, unit), site));
            }

            var crews = new List<QueryHandle<CrewMember>>();
            QueryHandle<OnTile> at = default;
            QueryHandle<byte> tiles = default;
            if (asking)
            {
                for (var slot = 0; slot < snapshot.Count; slot++)
                    crews.Add(session.CrewOf(snapshot.IdOf(slot)));
                at = session.At(45, 41);
                tiles = session.TilesOf();
            }

            session.Step(1);
            SimWorkerKit.Settle(session);

            if (asking)
            {
                foreach (var crew in crews)
                    seen += Read(crew);
                seen += Read(at) + Read(tiles);
            }
            if (session.Tick % RunCommand.ChecksumEvery == 0)
                file.WriteLine($"{session.Tick} {SimWorkerKit.OnSim(session, sim => sim.Checksum()):x16}");
        }
        return seen;
    }

    // An answer's items, which a settled step makes ready.
    private static int Read<T>(QueryHandle<T> handle)
        where T : unmanaged
    {
        Assert.True(handle.TryGet(out var answer), "An answer not ready after a settled step.");
        return answer.Length;
    }

    // The entity whose id is `value`, found by its slot as a presenter finds it.
    private static SimId IdOf(Snapshot snapshot, long value)
    {
        for (var slot = 0; slot < snapshot.Count; slot++)
        {
            if (snapshot.IdOf(slot).Value == value)
                return snapshot.IdOf(slot);
        }
        throw new InvalidOperationException($"No entity {value} in the snapshot.");
    }

    // The site under construction standing on `at`, as `--build` finds it.
    private static SimId SiteAt(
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
}
