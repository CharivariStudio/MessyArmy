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
        var (back, to) = (positions.Current(0), Near(game.Map, positions.Current(0)));
        var place = CanPlace.Of(data, Buildings.Warehouse, x, y);
        var (waited, read, moved, frames, arrived) = (0L, 0L, 0L, 0, true);
        var (ran, flags) = (0L, 0L);
        var asked = new Answers();

        // A frame as the host and the views run it: the host's step first, a tick asked of the paused worker or none
        // of the running one; then the views reading the snapshot and the answers the step took, a move sent when there
        // is one, and every query asked again.
        void Frame(Position? goal)
        {
            // The test waiting for the worker, which no frame does; running, past a tick's length now and then, the clock
            // ticking on its own between frames.
            waited += Carried(
                session,
                paused ? 0
                    : frames++ % 10 == 0 ? 60
                    : 2
            );
            session.Step(paused ? 1 : 0);
            if (paused)
                waited += Carried(session, 0); // the tick run before the views ask: every run's answers read one tick
            read += asked.Read();
            for (var slot = 0; slot < snapshot.Count; slot++)
                moved += positions.Has(slot) && positions.Current(slot) != positions.Previous(slot) ? 1 : 0;
            _ = (snapshot.Rejections.Length, snapshot.Map.Changes.Length, snapshot.Templates.Changed.Length);
            ran += snapshot.Ran.Length; // #407: the moves that ran, and a flag for each still to run
            foreach (var order in session.Pending<MoveUnit>())
                flags += order.Command.To.X;
            if (goal is { } sent)
                session.Send(new MoveUnit(unit, sent));
            asked.Ask(session, unit, place);
        }

        // Unit 0 sent to `to` and back, a frame at a time until it stands on each: every state a walk meets, its route
        // searched, walked and ended, the same each time round.
        void There()
        {
            foreach (var goal in (ReadOnlySpan<Position>)[to, back])
            {
                Frame(goal);
                for (var frame = 0; frame < 4_000 && positions.Current(0) != goal; frame++)
                    Frame(null);
                arrived &= positions.Current(0) == goal; // asserted after: an assert allocates
            }
        }

        // Every buffer grown, on both threads: three times, a frame apart, so each of an ask's two answer buffers, which
        // take turns frame by frame, has held the longest answers (a route's, a dev build's), whichever tick the running
        // worker answered at.
        for (var round = 0; round < 3; round++)
        {
            There();
            Frame(null);
        }
        _ = Allocated.Now(); // a blocking GC: none in the background from here, to end in a thread's count (#202)
        Frame(null);
        _ = Carried(session, 0); // the worker's count written after that GC
        var worker = SimWorkerKit.WorkerAllocated(session);
        var (presenter, flecs, own) = Allocated.Now();
        (waited, read, moved, ran) = (0, 0, 0, 0);
        There();
        var (presenterAfter, flecsAfter, ownAfter) = Allocated.Now();
        presenter = presenterAfter - presenter - waited;
        _ = Carried(session, 0); // the last frame's orders and tick
        worker = SimWorkerKit.WorkerAllocated(session) - worker;

        Assert.True(
            arrived && read > 0 && moved > 0 && ran == 2 && flags > 0,
            $"arrived {arrived}, {read} answers read, {moved} moves seen, {ran} orders ran"
        );
        Assert.Equal((0L, 0L, 0L, 0L), (presenter, worker, flecsAfter - flecs, ownAfter - own));
    }

    // The centre of the nearest tile 4 tiles from `from` both ways, on a diagonal, that a route leads to by the
    // terrains' costs under walk, a small body's: a short walk, so a round trip takes a few seconds of the clock.
    private static Position Near(MessyMap map, Position from)
    {
        var reference = new PathReference(
            map.Size,
            map.Size,
            map.Costs(map.Terrains.Kind(MessyTerrains.Walk, "small"))
        );
        var (fx, fy) = (from.X / MessyMap.TileSize, from.Y / MessyMap.TileSize);
        for (var ring = 4; ring < map.Size; ring++)
        {
            foreach (var (dx, dy) in (ReadOnlySpan<(int, int)>)[(1, 1), (-1, 1), (1, -1), (-1, -1)])
            {
                var (x, y) = (fx + (dx * ring), fy + (dy * ring));
                var on = x >= 0 && y >= 0 && x < map.Size && y < map.Size;
                if (on && reference.Cost(MovementTests.TileOf(map, from), (y * map.Size) + x) > 0)
                    return MessyMap.Centre(x, y);
            }
        }
        throw new InvalidOperationException("No tile near enough has a route.");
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
