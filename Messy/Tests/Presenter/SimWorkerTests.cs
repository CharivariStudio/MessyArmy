using System.Diagnostics;
using Loum;
using Loum.Core;
using Loum.Presentation;
using Loum.TestSupport;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Tests.Game;

namespace Messy.Tests.Presenter;

/// <summary>
/// Messy's game with its sim on a worker (decision 517 as amended, mode B, #402): a session disposed while its walkers'
/// routes are searched ends cleanly. <c>CrossModeTests</c> plays CI's checksum script through a worker among its modes
/// (#404).
/// </summary>
public sealed class SimWorkerTests
{
    private const ulong Seed = 1; // the run's own when it's given none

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
}

/// <summary>
/// Decision 49 for mode B (#404): a frame as the Godot host runs it with Messy's sim on a worker, its step, the
/// snapshot read, every query asked and a command sent, allocates nothing on the presenter's thread, nor do the ticks,
/// orders and answers it gives the worker on the worker's thread.
/// </summary>
[Collection(MovementAllocations.Name)]
public sealed class SimWorkerAllocationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_Godot_frame_with_Messy_s_sim_on_a_worker_allocates_nothing_on_either_thread(bool paused)
    {
        var data = BakedContent.Data;
        var game = MessyGame.New(data, 1, Factions.Goblin, Factions.Orc);
        CommandLogKit.Reserve(game.Sim, 10_000); // decision 414: the log grows by doubling, all logging allocates
        var (x, y) = ConstructionTests.NearestFreeForWarehouse(game.Map);
        using var session = new SimSession(game.Sim, thread: SimThread.Worker) { Paused = paused };
        var snapshot = session.Snapshot;
        var positions = snapshot.Component<Position>();
        var unit = snapshot.IdOf(0);
        var (back, to) = (positions.Current(0), SessionTests.Away(game.Map, positions.Current(0)));
        var place = CanPlace.Of(data, Buildings.Warehouse, x, y);
        var (waited, read, moved) = (0L, 0L, 0L);
        var asked = new Answers();

        // A frame as the host and the views run it: the host's step first, a tick asked of the paused worker or none
        // of the running one; then the views reading the snapshot and the answers the step took, a move sent now and
        // then, and every query asked again.
        void Frame(int frame)
        {
            // The test waiting for the worker, which no frame does; running, past a tick's length now and then, the clock
            // ticking on its own between frames.
            waited += Carried(
                session,
                paused ? 0
                    : frame % 10 == 0 ? 60
                    : 2
            );
            session.Step(paused ? 1 : 0);
            read += asked.Read();
            for (var slot = 0; slot < snapshot.Count; slot++)
                moved += positions.Has(slot) && positions.Current(slot) != positions.Previous(slot) ? 1 : 0;
            _ = (snapshot.Rejections.Length, snapshot.Map.Changes.Length, snapshot.Templates.Changed.Length);
            if (frame % 20 == 0)
                session.Send(new MoveUnit(unit, frame % 40 == 0 ? to : back));
            asked.Ask(session, unit, place);
        }

        for (var frame = 0; frame < 100; frame++)
            Frame(frame); // every buffer grown, on both threads
        _ = Allocated.Now(); // a blocking GC: none in the background from here, to end in a thread's count (#202)
        Frame(100);
        _ = Carried(session, 0); // the worker's count written after that GC
        var worker = SimWorkerKit.WorkerAllocated(session);
        var (presenter, flecs, own) = Allocated.Now();
        (waited, read, moved) = (0, 0, 0);
        for (var frame = 0; frame < 300; frame++)
            Frame(frame);
        var (presenterAfter, flecsAfter, ownAfter) = Allocated.Now();
        presenter = presenterAfter - presenter - waited;
        _ = Carried(session, 0); // the last frame's orders and tick
        worker = SimWorkerKit.WorkerAllocated(session) - worker;

        Assert.True(read > 0 && moved > 0, $"{read} answers read, {moved} moves seen");
        Assert.Equal((0L, 0L, 0L, 0L), (presenter, worker, flecsAfter - flecs, ownAfter - own));
    }

    // Sleeps `sleep` ms, the clock running meanwhile, then waits until the worker has carried out every order, taking
    // nothing: what the sleep and the waiting allocated on this thread, a thread's first sleep among it.
    private static long Carried(SimSession session, int sleep)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        if (sleep > 0)
            Thread.Sleep(sleep);
        var since = Stopwatch.GetTimestamp();
        var spinner = new SpinWait();
        while (!SimWorkerKit.CarriedAll(session))
        {
            if (Stopwatch.GetElapsedTime(since) > TimeSpan.FromMinutes(1))
                Assert.Fail("The worker never carried the frame's orders.");
            spinner.SpinOnce();
        }
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    // Every query a view may ask, once a frame, and what came of them: the handles of the frame before, whose answers
    // the step took.
    private sealed class Answers
    {
        private QueryHandle<CrewMember> _crew;
        private QueryHandle<MadeFrom> _entry;
        private QueryHandle<OnTile> _at;
        private QueryHandle<PlaceTile> _place;
        private QueryHandle<byte> _tiles;
        private QueryHandle<MapPlacement> _placed;
#if LOUM_NAMES
        private QueryHandle<RoutePoint> _route;
        private QueryHandle<ChainPoint> _chain;
        private QueryHandle<bool> _reach;
        private QueryHandle<MapBox> _box;
        private QueryHandle<TileCost> _costs;
        private QueryHandle<MapLeaf> _pieces;
        private QueryHandle<MapPortal> _portals;
#endif

        // Each query asked again, as a view asks in each frame it needs the answer.
        public void Ask(SimSession session, SimId unit, CanPlace place)
        {
            _crew = session.CrewOf(unit);
            _entry = session.EntryOf(unit);
            _at = session.At(place.X, place.Y);
            _place = session.Ask<CanPlace, PlaceTile>(place);
            _tiles = session.TilesOf();
            _placed = session.PlacedOf();
#if LOUM_NAMES
            _route = session.RouteOf(unit);
            _chain = session.ChainOf(unit);
            _reach = session.ReachOf(unit);
            _box = session.BoxOf(unit);
            _costs = session.CostsOf(0);
            _pieces = session.PiecesOf(0);
            _portals = session.PortalsOf(0);
#endif
        }

        // The answers ready, by how many, each read: none before the first ask, nor those the worker was still giving as
        // the step took.
        public long Read()
        {
            var ready = Count(_crew) + Count(_entry) + Count(_at) + Count(_place) + Count(_tiles) + Count(_placed);
#if LOUM_NAMES
            ready += Count(_route) + Count(_chain) + Count(_reach) + Count(_box);
            ready += Count(_costs) + Count(_pieces) + Count(_portals);
#endif
            return ready;
        }

        private static long Count<T>(QueryHandle<T> handle)
            where T : unmanaged => handle.Ready && handle.TryGet(out _) ? 1 : 0;
    }
}
