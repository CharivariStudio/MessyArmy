using Loum.Core;

namespace Messy.Game.Systems;

/// <summary>
/// The walk (decisions 374, 411, 415, 416, 420, 425 and 432), and <see cref="MoveUnit"/>'s handler. An order is checked when
/// it runs, first in the tick: a point off the map is rejected. The walk's pass then gives each order to its unit, a
/// later order replacing an earlier one: the point moved to the nearest tile the unit's kind of movement crosses, and
/// the order rejected, changing nothing, when no route leads there from the end of the step the unit is on, or its
/// unit isn't a living mobile one. A unit that takes an order walks its step out and asks the way on from its end
/// (<see cref="Walk.Next"/>), the answer coming <see cref="SearchDelay"/> ticks later; it waits there if it arrives
/// first. An answer is the route's next turns, and the unit walks straight to the furthest it can reach at no more
/// effort than the route's own legs (string pulling, decision 420's note). Each walker spends its tick's effort along
/// that line, stretch by stretch from tile to tile, each at the pace of the tile it's in; what a stretch leaves of
/// the tick goes on into the next, and at a waypoint that isn't its goal into the next leg, which it asked for that
/// many ticks before reaching it, so the answer is there as it arrives and no turn costs it time; a leg shorter than
/// that is walked on the answer that gave it, the point it pulls on to held after it (decision 416 as amended, #311).
/// It stops exactly on its goal. No route is kept: a load asks again, of the same map, the save's (decision 449), and
/// takes each answer on the tick it was due; one asked before an edit and due after it is the edited map's either way
/// (decision 450).
/// Nothing weighs an order against a unit's own goals (decision 413); a move is a job of its own, a <see cref="MoveJob"/>
/// on the task layer through Loum's <see cref="Assigning"/> (decision 513), replacing the unit's task as the last order
/// wins, waiting under a job above (a need seen to), sent on again once that ends, completed once its walk ends and
/// cancelled when the walk refuses it; its walk marked as its task's (<see cref="OrderWalk"/>, a build's too), so a task
/// cancelled (<see cref="Unassign"/>) with none on its layer since stops its unit where it is. A load across a data edit moves a unit
/// standing where its kind can no longer go to the nearest tile it can cross, and has every other walker ask its way
/// again (<see cref="Repair"/>). It moves units only (decision 507): the map and its routes are <see cref="MapSystem"/>'s,
/// which edits them together (<see cref="SetTerrain"/>, decision 432), first in the tick, the routes in their turn
/// among the searches, so each walker asks its way on of the map as it then is. The walk reads what the tick's edits
/// changed (<see cref="MapSystem.EditedOn"/>): in the pass, before its tick is walked, each unit on a tile an edit
/// closed to its kind is moved to the nearest place it can cross, as the repair moves one (decision 442), and each
/// walker whose way is cut asks it again at once. A system's pass sends a unit too (<see cref="Send"/>, decision 513):
/// the walk a job asks for itself, given on the next tick as an order then, before that tick's player's orders, which
/// replace it.
/// </summary>
/// <remarks>
/// The searches run on Loum's path workers across ticks (<see cref="PathSearches"/>), never in this pass; an answer
/// is a pure function of the map and two points (<see cref="Map.WayOn"/>, the Mosaic's or JPSW's, decision 433),
/// taken on the tick the unit's <see cref="Walk.Due"/> says, whatever thread searched it and however long it took:
/// a search not done by then makes that tick wait. The pull is this pass's, on the sim's thread, from the answer's
/// turns.
/// </remarks>
internal sealed partial class MovementSystem : ISystem, ICommandHandler<MoveUnit>, ILoadRepair
{
    // What became of an order of this tick: not looked at yet, taken by its unit (or replaced by a later one), or
    // the refusal it's rejected for once the pass has run.
    private const int Pending = 0,
        Taken = -1;

    /// <summary>
    /// Decision 415's k: how many ticks after a unit asks its next waypoint the answer comes, 100 ms at Messy's 20
    /// ticks a second. A unit asks that many ticks before it reaches its waypoint, and an order's first waypoint comes
    /// that many ticks after the order runs.
    /// </summary>
    internal const int SearchDelay = 2;

    /// <summary>
    /// The effort a tick at speed 1 gives, and a milli-tile of terrain costing 1 takes: a straight step centre to
    /// centre on it is 4,000, twice what the search counts it (decision 420's scale, <see cref="Map.Straight"/>
    /// a tile's two costs) over a tile's milli-tiles (<see cref="Walk"/>).
    /// </summary>
    internal const int EffortPerSpeed = 2 * 2 * Map.Straight / MessyMap.TileSize;

    /// <summary>The most turns an answer carries, what a route is pulled across at most before the unit asks again.</summary>
    internal const int MostTurns = PathSearches.MostTurns;

    private static readonly DrawPurpose Placing = DrawPurpose.Of("place"); // decision 418: which tile a unit spawned in play takes

    // The map's system (decision 507): it edits the map and its routes, and says what each tick's edits changed.
    private readonly MapSystem _mapping;

    // The map, the same object the map's system holds: its tiles change by that system's edits alone, and a save holds
    // them through its tables (decision 449).
    private readonly MessyMap _map;
    private readonly WalkerQuery _walkers;
    private readonly StillQuery _still;
    private readonly CommandRejections _rejections;
    private readonly Assigning _assigning; // decision 513: a player's move is a job, replacing its unit's task
    private readonly SpawnSystem _spawning;
    private readonly MoverQuery _movers; // decision 513: the move orders running
    private readonly int _moveLayer; // decision 513: a move order's layer, its entry's
    private readonly StrayQuery _strays; // decision 513: units walking a move order's walk whose order is gone
    private readonly PathSearches _searches; // decision 415: Loum's path workers, asked on one tick and taken on a later one
    private readonly SimRandom _random; // drawn from by key only (D3): placing a unit spawned in play
    private readonly int _delay; // decision 415's k, in ticks
    private readonly TurnCuts _cuts; // decision 468: how a turn's corner is cut, the data's (decision 469)
    private readonly bool _wraps; // decision 470: whether a turn is wrapped round the corners it bends at, but in a test

    [NotSimState(
        "fixed at setup, by route kind: the radius a turn's arcs keep (decision 470), its body's (decision 474), or a test's"
    )]
    private readonly int[] _radii;

    [NotSimState(
        "the map's routes, the map's system's (MapSystem.Routes): read here, made and edited there; none when the data has no kind"
    )]
    private readonly Map? _ways;

    [NotSimState("scratch: this tick's orders, empty between ticks")]
    private (SimId Unit, Position To, CommandStamp Stamp, int Outcome, bool Job)[] _orders = new (
        SimId,
        Position,
        CommandStamp,
        int,
        bool
    )[16];

    [NotSimState("scratch: the orders' places sorted by unit, empty between ticks")]
    private (long Unit, int Order)[] _byUnit = new (long, int)[16];

    [NotSimState("scratch: how many orders this tick, 0 between ticks")]
    private int _count;

    // Decision 513: the walks systems' passes asked, each given on the tick after it was asked; saved as their table.
    private readonly SentWalks _sent = new();

    [NotSimState("scratch: the units whose walk a pass sent was refused this tick, empty between ticks")]
    private readonly HashSet<long> _refused = [];

    [NotSimState(
        "scratch: the units stopped this tick, their task gone, whose walk sent last tick isn't given; empty between ticks"
    )]
    private readonly HashSet<long> _stopped = [];

    [NotSimState(
        "whether the path workers were handed what the units have in flight: when a search starts, never what it answers (decision 450)"
    )]
    private bool _asked;

    internal MovementSystem(
        SystemSetup setup,
        MapSystem mapping,
        int delay = SearchDelay,
        TurnCuts? cuts = null,
        bool wraps = true,
        int radius = 0
    )
    {
        _mapping = mapping;
        _map = mapping.Map;
        _ways = mapping.Routes;
        _searches = mapping.Searches;
        _delay = delay;
        _cuts = cuts ?? TurnCuts.Default; // the data's way unless said, as MessySystems.Add's
        _wraps = wraps;
        _radii = _map.Terrains.Radii();
        if (radius > 0)
            Array.Fill(_radii, radius);
        _walkers = WalkerQuery.Build(setup.World);
        _still = StillQuery.Build(setup.World);
        _rejections = setup.Rejections();
        _assigning = setup.Assigning();
        _assigning.Register<MoveJob>();
        _moveLayer = _assigning.LayerOf<MoveJob>();
        _strays = StrayQuery.Build(setup.World);
        _spawning = setup.SpawnSystem();
        _movers = MoverQuery.Build(setup.World);
        _random = setup.Random;
        if (setup.Loaded<SentWalk>() is { } waiting)
            _sent.Load(waiting.Rows); // asked on the saving run's last tick: given on this one's first
        setup.Table(_sent);
        setup.Handle<MoveUnit>(this);
    }

    /// <summary>
    /// Sends <paramref name="unit"/> to <paramref name="to"/> from a system's pass on <paramref name="tick"/> (decision
    /// 513): the walk a job asks for itself, a resumed task's way back to its spot, later a woodcutter's next tree. It
    /// cancels nothing, no command being sent. It's given on the next tick as an order run then would be, before that
    /// tick's player's orders: of a unit's orders on one tick only the last is given (decision 413), so a player's order
    /// queued then replaces it, even one this pass refuses (no route), and one run on the tick it was asked on, given
    /// before it, is replaced by it; an order refused as it runs, off the map, is none. Of a unit's walks asked on one
    /// tick, the last asked is given, so a pass sending one unit from several rows orders those asks itself (decision
    /// 402: rows come in another order after a load). Its point goes where an order's does; no route leading there, or a
    /// unit that isn't a living mobile one, it changes nothing and no one is told: the asking system sees where its unit
    /// walks. A save holds it while it waits (<see cref="SentWalk"/>), so a load gives it on the same tick.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="to"/> is off the map.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="tick"/> isn't the asking pass's own: it's before a walk asked already.</exception>
    [ChangesSim] // decision 517: no query's handler sends a walk
    internal void Send(in Tick tick, SimId unit, Position to)
    {
        if (!_map.Holds(to))
        {
            throw new ArgumentOutOfRangeException(
                nameof(to),
                to,
                "A unit is sent to a point of the map (decision 513)."
            );
        }
        _sent.Add(tick.Number, unit, to);
    }

    /// <inheritdoc/>
    public void Handle(in Tick tick, in Command<MoveUnit> command)
    {
        if (!_map.Holds(command.Value.To))
        {
            _rejections.Reject(command.Stamp, (int)MoveRefusal.OffMap);
            return;
        }
        if (!_mapping.Walkable)
        {
            _rejections.Reject(command.Stamp, (int)MoveRefusal.NoWalkableTile);
            return;
        }
        // Decision 513: the last order wins, so the player's move is a job of its own, replacing the unit's task, before
        // the pass checks the unit and its route, as a move refused there is still the last order (its job then
        // cancelled). Under a job above the task (a need seen to), it waits, the walk not started: given when that ends.
        var unit = command.Value.Unit;
        var job = _spawning.IsAliveOrAsked(unit) && !_spawning.DespawnAsked(unit);
        if (job)
        {
            var active = _assigning.ActiveLayer(unit);
            var waits = active >= 0 && active < _moveLayer;
            _assigning.Assign(unit, new MoveJob(command.Value.To, waits ? 0 : tick.Number - 1, 0)); // seen: its walk given now
            if (waits)
                return;
            _spawning.Add<OrderWalk>(unit); // its walk the order's, stopped if the order goes otherwise
        }
        if (_count == _orders.Length)
        {
            Array.Resize(ref _orders, _orders.Length * 2);
            Array.Resize(ref _byUnit, _byUnit.Length * 2);
        }
        _orders[_count] = (command.Value.Unit, command.Value.To, command.Stamp, Pending, job);
        _byUnit[_count] = (command.Value.Unit.Value, _count);
        _count++;
    }

    /// <inheritdoc/>
    public void Run(in Tick tick)
    {
        // Decision 415: every answer due this tick, each search of them done, a late one waited for. Before any unit
        // is looked at, so what a unit finds doesn't hang on its row's place.
        _searches.Deliver(tick);
        var now = tick.Number;
        if (!_asked)
        {
            AskAgain(now);
            _asked = true;
        }
        var byUnit = _byUnit.AsSpan(0, _count);
        // D5: by unit, then by the order's place among the tick's, (tick, player, sequence): the last is the one kept.
        byUnit.Sort(static (a, b) => a.Unit != b.Unit ? a.Unit.CompareTo(b.Unit) : a.Order.CompareTo(b.Order));
        var edited = _mapping.EditedOn(tick); // decision 507: what the map's system edited this tick, read once its commands ran
        var opened = _mapping.OpenedOn(tick);
        var sent = _sent.Due(now); // decision 513: the walks passes asked before this tick
        Stop(); // decision 513: before any unit walks its tick
        foreach (var chunk in _walkers.Chunks)
        {
            var units = chunk.SimId;
            var positions = chunk.Position;
            var walks = chunk.Walk;
            var mobiles = chunk.Mobile;
            for (var row = 0; row < positions.Length; row++)
            {
                // A unit spawned in play, nowhere yet, placed first (#108): its order, if any, then goes from there.
                if (positions[row] == Position.Nowhere)
                    Place(units[row], tick, ref positions[row], ref walks[row]);
                // Decision 440, #150: a walker's goal on a tile this tick's edits closed to it, seen before it's moved
                // or walked, which would let that goal go.
                var followed =
                    edited.Length > 0 ? Followed(edited, positions[row], walks[row], mobiles[row].Kind) : null;
                // Decision 442: off a tile this tick's edits closed to it, before anything else of its tick; and for a
                // body, off ground the edits brought within its radius, its way on asked again where they cut it
                // (decision 474).
                if (edited.Length > 0)
                {
                    MoveOff(units[row], edited, opened, ref positions[row], ref walks[row], mobiles[row].Kind, now);
                    KeepClear(units[row], edited, positions[row], ref walks[row], mobiles[row].Kind, now);
                }
                // Its tick walked first, an answer due now taken with it; then its order, which changes where it goes
                // from the end of the step it's then on, and nothing of this tick. So an order doesn't void an answer
                // that came this very tick: a unit ordered again every `_delay` ticks still moves.
                Step(units[row], ref positions[row], ref walks[row], mobiles[row], now);
                // Its goal moved as an order onto it is (decision 440), given like one: a player's order of this
                // tick, given after it, still has the last word. Refused, no route leading there, it goes on as it
                // was, and stops where its way ends.
                if (followed is { } goal)
                    _ = Order(units[row], positions[row], ref walks[row], mobiles[row].Kind, now, goal);
                var last = byUnit.Length > 0 ? LastOf(byUnit, units[row].Value) : -1;
                // Decision 513: a walk a pass asked, given as an order of this tick's before the player's, which replace
                // it. Refused, it changes nothing, and no one is told: no command was sent.
                if (
                    last < 0
                    && sent > 0
                    && _sent.LastFor(units[row]) is { } to
                    && !_stopped.Contains(units[row].Value)
                    && Order(units[row], positions[row], ref walks[row], mobiles[row].Kind, now, to) != Taken
                )
                {
                    _refused.Add(units[row].Value); // decision 513: a move job it was sent for ends cancelled
                }
                // Decision 513: an order whose move job a later command of the tick cancelled or replaced with another
                // task is no order: its end said so. One given no job (its unit spawned by a later command) is given.
                if (last >= 0 && _orders[byUnit[last].Order].Job && !_assigning.Holds<MoveJob>(units[row]))
                    Drop(byUnit, last, units[row]);
                else if (last >= 0)
                    Give(byUnit, last, units[row], positions[row], ref walks[row], mobiles[row].Kind, now);
            }
        }
        _sent.DropDue();
        _stopped.Clear();
        if (_count > 0)
        {
            RejectRefused(byUnit);
            _count = 0;
        }
        Move(tick);
    }

    // Decision 513: each move order running sent on when fresh, just resumed from under a job above it (or given while
    // one ran), its walk given on the next tick; completed once the walk it sent ends, arrived or stopped where its way
    // ended; cancelled when the walk's pass refused the walk it sent (no route left), its unit going on as it was. A
    // player's order refused was cancelled already (`RejectRefused`). After the walkers, so a walk given this tick is
    // seen under way. Allocation-free once the refused set has grown: a pass over the move orders running, a few units.
    private void Move(in Tick tick)
    {
        var now = tick.Number;
        foreach (var row in _movers)
        {
            ref var job = ref row.MoveJob;
            if (job.Sent == now - 1 && _refused.Contains(row.SimId.Value))
            {
                _assigning.Cancel<MoveJob>(row.SimId); // the walk it sent was refused, no route left: it goes nowhere
                _spawning.Remove<OrderWalk>(row.SimId); // its walk, unchanged, no order's to stop
                continue;
            }
            var fresh = job.Seen != now - 1;
            job.Seen = now;
            if (fresh)
            {
                Send(tick, row.SimId, job.To);
                job.Sent = now;
                _spawning.Add<OrderWalk>(row.SimId);
                continue;
            }
            if (row.Walk.Goal != row.Position)
                continue; // under way
            _assigning.Complete<MoveJob>(row.SimId); // its walk ended, arrived or stopped where its way ended
            _spawning.Remove<OrderWalk>(row.SimId);
        }
        _refused.Clear();
    }

    // Decision 513: each unit walking its task's walk (a move order's, a build's) whose task is gone, cancelled
    // (`Unassign`, a build's site removed) and none on its layer since, stops where it is, before any unit walks its
    // tick, and loses its mark; a walk its task's pass sent last tick isn't given. One whose task another replaced still
    // holds a task, its new walk taking over from the step it's on as an order replacing an order always did; one whose
    // task waits under a need still holds it, the need's walk taking over. A pass over the mark's tables: the few units
    // walking for a task, each looked up in the jobs' index.
    private void Stop()
    {
        foreach (var row in _strays)
        {
            // Its task's walk, or one a new task takes over from the step it's on: the move's layer is the task's.
            if (!_assigning.Of(row.SimId, _moveLayer).IsNone)
                continue;
            // Under a job above (a need seen to), its walk is that job's: the task paused had left it already.
            var active = _assigning.ActiveLayer(row.SimId);
            if (active < 0 || active >= _moveLayer)
            {
                row.Walk = Standing(row.Position);
                _stopped.Add(row.SimId.Value); // a walk its task's pass sent last tick, not given yet, is no one's now
            }
            _spawning.Remove<OrderWalk>(row.SimId);
        }
    }

    // A unit spawned in play placed as a starting unit is (decision 412, #108): on the centre of one of the two tiles
    // any unit can stand on nearest the map's centre, drawn by its id and the tick, so the same wherever its row is
    // and after a load; standing there. On a map with no such tile it stays nowhere, its orders refused.
    private void Place(SimId unit, in Tick tick, ref Position position, ref Walk walk)
    {
        var places = _mapping.SpawnPlaces;
        if (places.Length == 0)
            return;
        var draw = _random.For(unit, tick, Placing);
        position = places[draw.Next(places.Length)];
        walk = Standing(position);
    }

    // Decision 442: a unit standing on a tile of a rectangle this tick's edits changed, `edited`, that its kind can
    // no longer cross, moved to the nearest place it can, by the rule a load's repair moves one by and an order's
    // point is moved by (MessyMap.Reachable). A walker keeps its goal and asks its way on from there, the answer
    // the delay later, or stands for good where no route is left (AskOn); a unit standing on its goal stands on
    // the new place. Where its kind crosses no tile of the map any more, it stands where it is, its orders refused
    // (`NoWalkableTile`). A step the edit closed is let go here too, so nothing of the walk leads onto the tile.
    // A kind the edits gave tiles to cross where it had none (#150) has each of its units on a closed tile moved so,
    // wherever it stands: one its kind crossed no tile for stood there, its orders refused, and waits no longer.
    // On the sim's thread, in the pass's row order, from the map alone: the same at any threads and path workers.
    // A body (decision 474) is moved so off a point the edits closed or brought within its radius, on a tile of one of
    // `edited` or beside it, as an order onto it would be moved. `opened`: by kind, whether the edits gave it tiles to
    // cross where it had none.
    private void MoveOff(
        SimId unit,
        ReadOnlySpan<(int X, int Y, int Width, int Height)> edited,
        ReadOnlySpan<bool> opened,
        ref Position position,
        ref Walk walk,
        int kind,
        long now
    )
    {
        if (!_map.Holds(position))
            return;
        // The cheap filter first: a body's room is a line test of the routes.
        if (!InAny(edited, position, Reach(kind)) && !((uint)kind < (uint)opened.Length && opened[kind]))
            return;
        if (_map.Cost(kind, position) != 0 && Room(kind, position))
            return;
        if (_map.Reachable(kind, position) is not { } to)
        {
            walk = Standing(position);
            return;
        }
        var wasOnGoal = position == walk.Goal;
        position = to;
        if (wasOnGoal)
            walk = Standing(to);
        else
            AskOn(unit, to, ref walk, kind, now);
    }

    // True when `point`, a point of the map, is on a tile of one of `rectangles`, in tiles, each grown by `grown` tiles
    // each way.
    private static bool InAny(
        ReadOnlySpan<(int X, int Y, int Width, int Height)> rectangles,
        Position point,
        int grown = 0
    )
    {
        int x = point.X / MessyMap.TileSize,
            y = point.Y / MessyMap.TileSize;
        foreach (var (left, top, width, height) in rectangles)
        {
            if (x >= left - grown && y >= top - grown && x - left < width + grown && y - top < height + grown)
                return true;
        }
        return false;
    }

    // How many tiles round an edit's rectangle a unit of the route kind at `kind` can be within its radius of the
    // rectangle's tiles: 1 for a body (decision 474, a radius of half a tile at most), 0 for a point.
    private int Reach(int kind) => _map.Terrains.Radius(kind) > 0 ? 1 : 0;

    // True when a unit of the route kind at `kind` has room to stand at `point`, a point of the map: for a body, its
    // radius clear of every shape, every tile it can't cross and the map's edge, the routes' line test of one point
    // (decision 474); always for a point, whose cell says it all.
    private bool Room(int kind, Position point) =>
        _map.Terrains.Radius(kind) == 0 || _map.LineClear(kind, point, point);

    // Decision 474: a body walking whose way on, from where it is through the points its walk holds, an edit of this
    // tick brought within its radius of a tile it can't cross, stands where it is and asks its way on from there, as
    // a walker whose step an edit closed does (`Stepping`); one standing, or a point, keeps its walk.
    private void KeepClear(
        SimId unit,
        ReadOnlySpan<(int X, int Y, int Width, int Height)> edited,
        Position position,
        ref Walk walk,
        int kind,
        long now
    )
    {
        if (_map.Terrains.Radius(kind) == 0 || (walk.Left == 0 && walk.Next == position) || !_map.Holds(position))
            return;
        var at = position;
        var cuts = (uint)walk.CutsLeft > 3 ? 0 : walk.CutsLeft;
        for (var place = -1; place <= cuts; place++)
        {
            var to = place switch
            {
                -1 => walk.Left > 0 ? walk.StepEnd : at,
                0 => walk.Next,
                _ => CutPoint(walk, place),
            };
            if (to == at)
                continue;
            if (!_map.Holds(to) || (Near(edited, at, to) && !_map.LineClear(kind, at, to)))
            {
                AskOn(unit, position, ref walk, kind, now);
                return;
            }
            at = to;
        }
    }

    // True when the line from `from` to `to` passes within a tile of one of `rectangles`: where an edit of them can
    // bring it within a body's radius of what it can't cross.
    private static bool Near(ReadOnlySpan<(int X, int Y, int Width, int Height)> rectangles, Position from, Position to)
    {
        long left = (Math.Min(from.X, to.X) / MessyMap.TileSize) - 1,
            top = (Math.Min(from.Y, to.Y) / MessyMap.TileSize) - 1,
            right = (Math.Max(from.X, to.X) / MessyMap.TileSize) + 1,
            bottom = (Math.Max(from.Y, to.Y) / MessyMap.TileSize) + 1;
        foreach (var (x, y, width, height) in rectangles)
        {
            if (x <= right && x + width - 1 >= left && y <= bottom && y + height - 1 >= top)
                return true;
        }
        return false;
    }

    // Decision 440 for a walk under way (#150): the goal of a unit walking, `walk.Goal`, on a tile of `edited` its
    // kind no longer crosses, or for a body within a tile of `edited` where its radius no longer has room (decision
    // 474), moved where an order onto it goes (MessyMap.Reachable); null when it stands, its goal is still open, or its
    // kind crosses no tile at all.
    private Position? Followed(
        ReadOnlySpan<(int X, int Y, int Width, int Height)> edited,
        Position position,
        in Walk walk,
        int kind
    )
    {
        var goal = walk.Goal;
        if (goal == position || !_map.Holds(goal) || !InAny(edited, goal, Reach(kind)))
            return null;
        if (_map.Cost(kind, goal) != 0 && Room(kind, goal))
            return null;
        return _map.Reachable(kind, goal);
    }

    // What the units have in flight handed to the path workers, on a sim's first tick: after a load, each search a
    // save held begins again here, and is taken on the tick it was due (decision 415). A new sim has none. What's due
    // this very tick is searched as it's taken.
    private void AskAgain(long now)
    {
        foreach (var chunk in _walkers.Chunks)
        {
            var units = chunk.SimId;
            var walks = chunk.Walk;
            var mobiles = chunk.Mobile;
            for (var row = 0; row < walks.Length; row++)
            {
                ref var walk = ref walks[row];
                // No further off than this build asks: any other is asked again as its unit's tick finds it.
                if (walk.Due <= now || walk.Due - now > _delay)
                    continue;
                // The way on asked as the unit neared its waypoint, which a load across a data edit may have put
                // further off, at the map's costs now, than the ticks left: the answer would come before the unit
                // is there, and be lost. Let go, it's asked again in time (Step). An order's, asked from the step's
                // end, is taken there whenever it comes.
                var ticks = walk.Due - now + 1;
                if (
                    walk.Left > 0
                    && (walk.CutsLeft > 0 || walk.StepEnd != walk.Next)
                    && !Within(walk, mobiles[row].Kind, ticks * EffortPerSpeed * mobiles[row].Speed)
                )
                {
                    walk.Due = 0;
                    continue;
                }
                Ask(units[row], walk, mobiles[row].Kind);
            }
        }
    }

    // The last place among `byUnit`, sorted by unit, holding `unit`: its last order of the tick; -1 for none.
    private static int LastOf(ReadOnlySpan<(long Unit, int Order)> byUnit, long unit)
    {
        int low = 0,
            high = byUnit.Length - 1,
            last = -1;
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            if (byUnit[middle].Unit <= unit)
            {
                if (byUnit[middle].Unit == unit)
                    last = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }
        return last;
    }

    // The tick's last order for `unit`, at `last` among `byUnit`, given to it once its tick is walked: its goal, and the
    // point it asks the way on from, where it waits for it. A unit on a step, part-way through or at its very start,
    // walks it out first, at its effort, and asks from its end (#112); a unit standing, from where it stands. The answer
    // comes `_delay` ticks later (decision 415), or, when an answer is still to come, on that one's tick: the new search
    // replaces it, due with it, so a unit ordered to another point every tick still sets off. Whether a route leads
    // there is known at once, so an order with none is refused now and the unit goes on as it was. An order to where
    // the unit is going already changes nothing: the same order given again each tick lands it where one order would.
    private void Give(
        ReadOnlySpan<(long Unit, int Order)> byUnit,
        int last,
        SimId unit,
        Position position,
        ref Walk walk,
        int kind,
        long now
    )
    {
        for (var i = last; i >= 0 && byUnit[i].Unit == unit.Value; i--)
            _orders[byUnit[i].Order].Outcome = Taken; // a unit's earlier orders are replaced, not rejected
        ref var order = ref _orders[byUnit[last].Order];
        var outcome = Order(unit, position, ref walk, kind, now, order.To);
        if (outcome != Taken)
            order.Outcome = outcome;
    }

    // The unit's orders of this tick dropped, its move job gone: neither given nor rejected.
    private void Drop(ReadOnlySpan<(long Unit, int Order)> byUnit, int last, SimId unit)
    {
        for (var i = last; i >= 0 && byUnit[i].Unit == unit.Value; i--)
            _orders[byUnit[i].Order].Outcome = Taken;
    }

    // An order to `to` given to the unit as `Give` says, or a goal an edit closed moved as one (decision 440): its
    // goal the point an order onto `to` goes to, and the way on asked. `Taken`, or the refusal it's rejected for,
    // the unit then going on as it was.
    private int Order(SimId unit, Position position, ref Walk walk, int kind, long now, Position to)
    {
        if (_map.Reachable(kind, to) is not { } goal)
            return (int)MoveRefusal.NoWalkableTile; // its kind crosses no tile at all
        var stepping = Stepping(walk, kind);
        // Mid-step, the way on is asked from the step's end, a point on its tile's edge: `TileOf` floors it, so a
        // step crossing that edge toward -x or -y asks from the tile the unit is leaving, the one ahead when it
        // crosses it toward +x or +y, the axis of the edge the step ends on deciding (#119).
        // Deterministic, and the route from the tile behind goes through the one ahead, so at worst one needless
        // turn, which the pull mostly takes out. Asking from the tile entered would need the step's direction when
        // the answer is taken, which a unit waiting on that point no longer holds (`Standing` keeps every point where
        // it stands): keeping it would change what a save holds for a waiting unit, so this stays as it is.
        var from = stepping ? walk.StepEnd : position;
        if (!Reaches(from, goal, kind))
            return (int)MoveRefusal.Unreachable; // decision 425: refused, and the unit goes on as it was
        if (goal == walk.Goal)
            return Taken; // where it's going already, or standing: nothing to ask again
        if (from == goal)
        {
            // Sent to its step's end, where it walks to and stops, or to where it stands.
            walk = stepping ? Uncut(walk) with { Goal = goal, Next = goal, Due = 0 } : Standing(position);
            return Taken;
        }
        var due = walk.Due > now ? walk.Due : now + _delay; // an answer still to come keeps its tick
        // No step to walk out: it waits where it stands. A cut it was on is let go: it asks from its step's end.
        walk = stepping ? Uncut(walk) : Standing(position);
        walk.Goal = goal;
        walk.Next = from;
        walk.Due = due;
        Ask(unit, walk, kind);
        return Taken;
    }

    /// <summary>
    /// True when a route leads from <paramref name="from"/> to <paramref name="goal"/>, a point of the map, for the kind
    /// at <paramref name="kind"/>: what the search would find, known at once (<c>Map.Reaches</c>); what a job's pass asks
    /// before it sends its unit (#282). False from a point off the map, where a load onto a smaller one can leave a unit,
    /// and for a kind that isn't one.
    /// </summary>
    internal bool Reaches(Position from, Position goal, int kind) =>
        _ways is { } ways
        && (uint)kind < (uint)ways.Kinds
        && _map.Holds(from)
        && ways.Reaches(kind, Point(from), Point(goal));

    // The way on from where the walk asks it (`AskedFrom`: `walk.Next`, or the last point it holds after it) to its
    // goal asked of the path workers, for tick `walk.Due` (decision 415): nothing when a point is off the map or its
    // kind isn't one, where taking the answer finds no route either.
    private void Ask(SimId unit, in Walk walk, int kind)
    {
        if (_ways is not { } ways || (uint)kind >= (uint)ways.Kinds)
            return;
        var from = AskedFrom(walk);
        if (!_map.Holds(from) || !_map.Holds(walk.Goal))
            return;
        _searches.Ask(walk.Due, unit, ways, kind, Point(from), Point(walk.Goal));
    }

    // Where the walk asks its way on from (decision 469): the last point it holds after `walk.Next`, a cut's, a
    // wrap's or a short leg's (#311), or with none left, `walk.Next`. A count no build wrote counts as none (`Step`
    // lets it go).
    private static Position AskedFrom(in Walk walk) =>
        walk.CutsLeft switch
        {
            1 => walk.Cut1,
            2 => walk.Cut2,
            3 => walk.Cut3,
            _ => walk.Next,
        };

    // The cut's point `walk.Next` is followed by, the `place`th from 1 to `walk.CutsLeft` (decision 469).
    private static Position CutPoint(in Walk walk, int place) =>
        place switch
        {
            1 => walk.Cut1,
            2 => walk.Cut2,
            _ => walk.Cut3,
        };

    // `walk` with no cut left: the cut's points let go, (0, 0) as a walk with none holds them.
    private static Walk Uncut(Walk walk) => walk with { Cut1 = default, Cut2 = default, Cut3 = default, CutsLeft = 0 };

    // On at a cut's point, `walk.Next` reached (decision 469): the next of the cut's points becomes it, with no search.
    private static void OnAlongCut(ref Walk walk)
    {
        walk.Next = walk.Cut1;
        walk.Cut1 = walk.Cut2;
        walk.Cut2 = walk.Cut3;
        walk.Cut3 = default;
        walk.CutsLeft--;
    }

    // A point as the map's routes take it (decision 429): the same milli-tiles.
    private static MapPoint Point(Position point) => new(point.X, point.Y);

    // The answer due this tick taken (decision 415): the route's next turns after `walk.Next`, where it stands or its
    // step ends, pulled to the one it walks straight to from there, which becomes `walk.Next`; or where that turn is
    // wrapped (decisions 470 and 471) or cut (decision 468), the wrap's or the cut's first point, the rest of it held
    // for after (decision 469); and where that's no more than `_delay` ticks off, the points the answer pulls on to
    // from there held after it (`Hold`, decision 416 as amended, #311). No route from there,
    // which an edit of the map (decision 432) or a load onto another one makes, or no clear line to anywhere it could
    // go on from (decision 463), and that point is its goal: it stands there.
    private void Take(SimId unit, ref Walk walk, in Mobile mobile)
    {
        walk.Due = 0;
        Span<MapPoint> turns = stackalloc MapPoint[MostTurns];
        Span<Position> way = stackalloc Position[TurnCuts.MostPoints];
        var count = Turns(unit, walk.Next, walk.Goal, mobile.Kind, turns);
        var reached = -1;
        var toward = -1;
        var points = count == 0 ? 0 : Way(walk.Next, walk.Goal, mobile, turns[..count], way, out reached, out toward);
        if (points == 0)
        {
            walk.Goal = walk.Next;
            return;
        }
        var start = walk.Next;
        Held(ref walk, way[..points]);
        Hold(ref walk, mobile, turns[..count], start, reached, toward);
    }

    /// <summary>
    /// The points a unit of <paramref name="mobile"/>'s kind and speed standing on <paramref name="from"/>, a point of
    /// the map, walks through on the answer it takes there on its way to <paramref name="goal"/>, into
    /// <paramref name="points"/>, room for <see cref="TurnCuts.MostPoints"/>: its next waypoint, then the points it
    /// holds after it, a cut's, a wrap's or a short leg's (decision 416 as amended, #311), the way on asked from the
    /// last. How many; 0 where it would stand there. Searched now, on this thread, as <see cref="NextWaypoint"/> is:
    /// what the debug view's route traces, and what a test sees the walk was given within a tick, which no tick's end
    /// shows.
    /// </summary>
    internal int Given(Position from, Position goal, in Mobile mobile, Span<Position> points)
    {
        Span<MapPoint> turns = stackalloc MapPoint[MostTurns];
        Span<Position> way = stackalloc Position[TurnCuts.MostPoints];
        var count = Turns(default, from, goal, mobile.Kind, turns);
        var reached = -1;
        var toward = -1;
        var found = count == 0 ? 0 : Way(from, goal, mobile, turns[..count], way, out reached, out toward);
        if (found == 0 || way[0] == from)
            return 0;
        var taken = Standing(from) with { Goal = goal };
        Held(ref taken, way[..found]);
        Hold(ref taken, mobile, turns[..count], from, reached, toward);
        points[0] = taken.Next;
        for (var place = 1; place <= taken.CutsLeft; place++)
            points[place] = CutPoint(taken, place);
        return taken.CutsLeft + 1;
    }

    // `walk` given `way`, 1 to TurnCuts.MostPoints points: the first its `Next`, the rest held after it (decision 469).
    private static void Held(ref Walk walk, ReadOnlySpan<Position> way)
    {
        walk.Next = way[0];
        walk.Cut1 = way.Length > 1 ? way[1] : default;
        walk.Cut2 = way.Length > 2 ? way[2] : default;
        walk.Cut3 = way.Length > 3 ? way[3] : default;
        walk.CutsLeft = way.Length - 1;
    }

    // Decision 416 as amended (#311): a walk whose leg from `start`, the waypoint the answer `turns` was asked from, to
    // where it would ask from next (`AskedFrom`: its new waypoint, or a cut's or a wrap's last point) is no more than
    // `_delay` ticks at its speed would reach that point before the answer asked from it came, and wait there. So it
    // holds the point the answer pulls on to from there, as decision 469 holds a cut's points, walks there with no
    // search, and asks from there as from any waypoint: from a turn of the answer, at `covered` among them, -1 where
    // the waypoint is none (its cell's centre, or one aside, decision 463), `PullOn` over the turns after it; where the
    // waypoint's turn is wrapped or cut, the turn the wrap or the cut leads on toward, at `toward`, the line from its
    // last point open to it. Held again from that point while the leg from `start` is still that near, the goal not
    // reached, the answer's turns not all used and a slot of the walk's left (three after `Next`): a short leg after a
    // short leg is walked on the same answer too. Counted from `start` alone, not from where the unit is on a step it
    // took the answer on (`Step`), so the walk holds what `Given` says, and holding more never makes a unit wait. A
    // held point's own turn is sharp: its cut or wrap would be the next answer's, as a waypoint's is. Where no line is
    // open on from there, nothing more is held. Same under every search.
    private void Hold(
        ref Walk walk,
        in Mobile mobile,
        ReadOnlySpan<MapPoint> turns,
        Position start,
        int covered,
        int toward
    )
    {
        var limit = (long)_delay * EffortPerSpeed * mobile.Speed;
        while (walk.CutsLeft < 3)
        {
            var from = AskedFrom(walk);
            if (from == walk.Goal || !Within(walk with { Left = 0, StepEnd = start }, mobile.Kind, limit))
                return;
            Position on;
            if (toward >= 0)
            {
                on = new Position(turns[toward].X, turns[toward].Y);
                if (!Straight(_map, mobile.Kind, from, on, out _))
                    return;
                (covered, toward) = (toward, -1);
            }
            else if (
                covered + 1 >= turns.Length
                || PullOn(from, mobile.Kind, turns[(covered + 1)..], out _, out var reached) is not { } pulled
            )
            {
                return;
            }
            else
            {
                on = pulled;
                covered += 1 + reached;
            }
            if (on == from)
                return; // the point it asks from already: nothing to walk on to
            walk.CutsLeft++;
            switch (walk.CutsLeft)
            {
                case 1:
                    walk.Cut1 = on;
                    break;
                case 2:
                    walk.Cut2 = on;
                    break;
                default:
                    walk.Cut3 = on;
                    break;
            }
        }
    }

    // Where a unit at `from`, a point of the map, walks next on its way to `goal`, given its route's next `turns`
    // from there, into `way`, room for TurnCuts.MostPoints: the waypoint it pulls to (`Pull`), or where it pulled to
    // one of the turns and that turn is wrapped round the obstacle corners it bends at (decision 470), the chain's
    // first corners' bends or arcs' points in its place, as many corners whole as the walk holds (decision 471), each
    // off what the wrap bends round (#263), or where it isn't, cut (decision 468), the cut's points in its place, the
    // walk going on from the last. A turn is wrapped or cut toward the one the walk would pull to from it
    // over the same turns, so it's tested against the walk's own next leg: not the goal, and not the answer's last turn,
    // whose leg on the answer doesn't say. How many, 0 when it stands: `Pull`'s null. A pure function of the map, the
    // two points, the turns and the unit's kind, radius and speed, so the debug view traces what the walk takes.
    // `reached`: the place among `turns` of the one it pulled to, which a wrap or a cut bends round; -1 when it's none
    // of them. `toward`: where it's wrapped or cut, the place among `turns` of the one the wrap or the cut leads on
    // toward, its last point on the way there; -1 otherwise.
    private int Way(
        Position from,
        Position goal,
        in Mobile mobile,
        ReadOnlySpan<MapPoint> turns,
        Span<Position> way,
        out int reached,
        out int toward
    )
    {
        toward = -1;
        if (Pull(from, goal, mobile.Kind, turns, out reached, out var into) is not { } next)
            return 0;
        way[0] = next;
        if (reached < 0 || next == goal || reached + 1 >= turns.Length || !(_wraps || _cuts.Cuts))
            return 1;
        if (PullOn(next, mobile.Kind, turns[(reached + 1)..], out var onto, out var further) is not { } after)
            return 1;
        // The two sharp legs as the pull priced them (the same line rule), so neither the wrap nor the cut tests them
        // again.
        var sharp = into + onto;
        Span<MapPoint> cut = stackalloc MapPoint[TurnCuts.MostPoints];
        var line = new WalkedLine(_map, mobile.Kind);
        var pace = Math.Max(1, mobile.Speed); // a tick's walk on terrain costing 1: no piece shorter, when it has more
        var count = 0;
        if (_wraps)
        {
            // Decisions 470 and 471: round the obstacle corners it bends at, the first ones' bends or arcs in its place.
            var radius = (uint)mobile.Kind < (uint)_radii.Length ? _radii[mobile.Kind] : 0;
            var corners = new WalkedCorners(_map, mobile.Kind, radius);
            count = TurnWraps.Wrap(
                ref line,
                ref corners,
                Point(from),
                Point(next),
                Point(after),
                sharp,
                radius,
                pace,
                cut
            );
            // Kept only where every point it holds stands off what it bends round (#263): a corner on the walk's own leg
            // whose cell lies beyond that leg, outside the triangle, is bent round from the wrong side, a milli-tile
            // into the cell, which the line test lets through where it's only dearer. The way on asked from there is
            // that cell's piece's, whose portal under the Mosaic can lead back to where the walk wrapped from, for
            // ever. Cut instead.
            if (count > 0 && !_map.OffObstacles(mobile.Kind, Point(from), Point(next), Point(after), cut[..count]))
                count = 0;
        }
        if (count == 0)
            count = _cuts.Cut(ref line, Point(from), Point(next), Point(after), sharp, pace, cut);
        if (count == 0)
            return 1; // decision 468: a cut through what the kind can't cross, or dearer, leaves the turn sharp
        for (var i = 0; i < count; i++)
            way[i] = new Position(cut[i].X, cut[i].Y);
        toward = reached + 1 + further;
        return count;
    }

    // Decision 470's corners for a wrap: the obstacles the map has for a walker of the kind, where it bends round them,
    // and past radius 0 the shapes' vertices just beside the triangle, which its arcs keep the radius off (decision
    // 474).
    private readonly struct WalkedCorners(MessyMap map, int kind, int radius) : IObstacleCorners
    {
        public ReadOnlySpan<MapPoint> Corners(MapPoint walker, MapPoint turn, MapPoint after) =>
            map.Corners(kind, radius, walker, turn, after);
    }

    // Decision 468's line rule for a cut: a straight line the walk takes (`Straight`) and what it costs it, between
    // two points a walker of the kind stands on, so each of the cut's points is one a step may end on.
    private readonly struct WalkedLine(MessyMap map, int kind) : ILineCost
    {
        public bool Line(MapPoint from, MapPoint onto, out long effort)
        {
            effort = 0;
            Position start = new(from.X, from.Y),
                end = new(onto.X, onto.Y);
            return map.Holds(start)
                && map.Holds(end)
                && map.Cost(kind, start) != 0
                && map.Cost(kind, end) != 0
                && Straight(map, kind, start, end, out effort);
        }
    }

    // True when the unit is on a step it can go on with: some of its effort left, no more than the whole, both ends
    // on the map, the step one stretch of a tile its kind crosses, and its end on one too, where the unit will stand
    // and ask from. Not standing, with nothing left; nor on a step a load across a data edit closed, or one off a map
    // made smaller, or one no build wrote, which a repair sets off again from where the unit stands, and which the
    // walk's tick lets go (#119). At a step's very start too, its tick spent landing there (#114): an order then has
    // it walk the step out and ask from its end. Once a tick for each walker: a stretch's integer arithmetic and two
    // of the map's costs.
    private bool Stepping(in Walk walk, int kind)
    {
        if (
            walk.Left <= 0
            || walk.Left > walk.Effort
            || walk.StepStart == walk.StepEnd
            || !_map.Holds(walk.StepStart)
            || !_map.Holds(walk.StepEnd)
            || _map.Cost(kind, walk.StepEnd) == 0
        )
        {
            return false;
        }
        Stretch(_map, walk.StepStart, walk.StepEnd, out var end, out var cell);
        return end == walk.StepEnd && _map.CellCost(kind, cell) != 0;
    }

    /// <summary>A unit standing at <paramref name="at"/>: every point there, no effort and nothing asked.</summary>
    internal static Walk Standing(Position at) =>
        new()
        {
            Goal = at,
            Next = at,
            StepStart = at,
            StepEnd = at,
        };

    /// <summary>
    /// Decision 416's <c>next_waypoint(grid, from, goal)</c>, pulled straight (decision 420's note): where a unit at
    /// <paramref name="from"/>, moving by the kind at place <paramref name="kind"/>, walks straight to next on the
    /// cheapest route to <paramref name="goal"/>, both points on the map. The furthest of the route's next turns the
    /// straight line reaches at no more effort than the route's legs to it, over tiles its kind crosses; the goal
    /// itself on the last leg, and on its own tile; null when no route leads there, the kind isn't one, a point is off
    /// the map, where a load onto a smaller map can leave a unit, or, under the Mosaic, a shape hides from
    /// <paramref name="from"/> its next turn, its cell's centre and every centre round it (decision 463). A pure function of the map and the two
    /// points: a load asks again and gets the same answer. Searched now, on this thread: what a load's repair and a
    /// debug view ask between ticks; in a tick a unit takes what the path workers searched (decision 415), the same
    /// turns, pulled the same way.
    /// </summary>
    internal Position? NextWaypoint(Position from, Position goal, int kind)
    {
        Span<MapPoint> turns = stackalloc MapPoint[MostTurns];
        var count = Turns(default, from, goal, kind, turns);
        return count == 0 ? null : Pull(from, goal, kind, turns[..count], out _, out _);
    }

    // The way on from `from` to `goal`, its next turns into `turns`, room for the most an answer carries: for `unit`
    // in a tick the answer the path workers were asked for it, and for no unit searched now. How many it has: none
    // when no route leads there, the kind isn't one or a point is off the map.
    private int Turns(SimId unit, Position from, Position goal, int kind, Span<MapPoint> turns)
    {
        if (_ways is not { } ways || (uint)kind >= (uint)ways.Kinds)
            return 0;
        if (!_map.Holds(from) || !_map.Holds(goal))
            return 0;
        return unit == default
            ? ways.WayOn(kind, Point(from), Point(goal), turns)
            : _searches.Answer(unit, ways, kind, Point(from), Point(goal), turns);
    }

    // Where a unit at `from`, a point of the map, walks straight to on the way to `goal`, given its route's next
    // `turns` from `from`'s tile, tiles' centres but the goal itself (decision 420's note, string pulling). The first turn, straight from `from` as
    // #112's first step went, off a tile's centre or not; then the furthest of the others the straight line from
    // `from` reaches, through no tile its kind can't cross nor past one's corner, at no more effort than the route's
    // own legs to it, in the walk's effort (stretch by stretch), stopping at the first that fails. When the line to
    // the first turn isn't open, which only a point off its tile's centre makes, that tile's centre first, where the
    // search began the route: under the Mosaic its leaf's, a sub-tile's where a footprint stands (decision 460), and
    // the lines asked of the routes too (decision 459). When the line to that centre isn't open either, a shape between
    // in its own cell under the Mosaic (decision 463), the nearest centre of a cell round it the line to is (`Aside`),
    // the way on asked from there; null when there's none, the unit standing there for good. On the goal's tile, the
    // goal itself. The route's last turn is the goal's point in place of its leaf's centre (loum_mosaic.h), so where
    // the line to it isn't open from there, a shape near it under the Mosaic, the goal's cell's centre, which the
    // route's own steps reach. `from` itself only when it's its tile's centre and the route's first leg isn't open
    // from there: a route of the map as it was before an edit (decision 432), or of another map than a load's, which
    // the caller asks again. `reached`: the place among `turns` of the one returned, -1 when it's none of them;
    // `effort`: what the straight line from `from` to the one returned costs, -1 when it's none of them.
    private Position? Pull(
        Position from,
        Position goal,
        int kind,
        ReadOnlySpan<MapPoint> turns,
        out int reached,
        out long effort
    )
    {
        reached = -1;
        effort = -1;
        var first = new Position(turns[0].X, turns[0].Y);
        Position best;
        if (Straight(_map, kind, from, first, out var legs))
        {
            best = first;
            reached = 0;
            effort = legs;
        }
        else
        {
            best = _map.CellCentre(from); // a sub-tile's under the Mosaic where a footprint stands (decision 460)
            if (!Straight(_map, kind, from, best, out legs))
                return Aside(from, kind); // decision 463: a shape between the unit and its cell's centre
            if (!Straight(_map, kind, best, first, out var leg))
            {
                var centre = _map.CellCentre(first);
                return best == from && first == goal && centre != first && Straight(_map, kind, from, centre, out _)
                    ? centre // the goal's leaf's centre, a run of the route's own steps away
                    : best; // the route's own leg, which the search found open: another map's routes
            }
            legs += leg;
        }
        best = Furthest(from, kind, best, first, legs, turns[1..], out var further, ref effort);
        if (further >= 0)
            reached = 1 + further;
        return best;
    }

    // Decision 468: where a walker pulls on to from `at`, a turn of its route, over `rest`, the route's turns after
    // it, as `Pull` does from a turn: the furthest the straight line reaches at no more effort than the route's legs,
    // with what that line costs, `effort`, and its place among `rest`, `reached`; null when the route's own first leg
    // from it isn't open, an answer of the map before an edit, or a held point's off the route (`Hold`).
    private Position? PullOn(Position at, int kind, ReadOnlySpan<MapPoint> rest, out long effort, out int reached)
    {
        var first = new Position(rest[0].X, rest[0].Y);
        effort = -1;
        reached = 0;
        if (!Straight(_map, kind, at, first, out var legs))
            return null;
        effort = legs;
        var best = Furthest(at, kind, first, first, legs, rest[1..], out var further, ref effort);
        reached = 1 + further; // -1 for `first`, the place 0
        return best;
    }

    // The furthest of `rest`, the route's turns after `at`, that the straight line from `from` reaches at no more
    // effort than the route's legs, `legs` theirs from `from` to `at`, stopping at the first that fails; `best` when
    // none. `reached`: the place in `rest` of the one returned, -1 for `best`; `line`: what the straight line from
    // `from` to the one returned costs, left as given for `best`.
    private Position Furthest(
        Position from,
        int kind,
        Position best,
        Position at,
        long legs,
        ReadOnlySpan<MapPoint> rest,
        out int reached,
        ref long line
    )
    {
        reached = -1;
        for (var i = 0; i < rest.Length; i++)
        {
            var point = new Position(rest[i].X, rest[i].Y);
            if (!Straight(_map, kind, at, point, out var leg))
                break; // the route's own leg, as above
            legs += leg;
            if (!Straight(_map, kind, from, point, out var straight) || straight > legs)
                break;
            best = point;
            at = point;
            reached = i;
            line = straight;
        }
        return best;
    }

    // Decision 463: the nearest centre of a cell round `from`'s own, one the kind at `kind` crosses, that a straight
    // line from `from` reaches clear, ties to the lower row then the lower column; null when there's none. The cells
    // round it are found by the points just past its edges and corners, a least cell's side apart, so a tile beside
    // sub-tiles has each of them looked at, and a whole tile beside a tile's sub-tiles is come on at several points:
    // each centre's line is asked once, one refused kept so. What a unit cut off from its next turn and its own cell's
    // centre walks to, asking the way on from there, a centre of the route's leaves.
    private Position? Aside(Position from, int kind)
    {
        var own = _map.CellOf(from, 0, 0);
        var step = _map.BySubTile ? MessyMap.TileSize / _map.SubTiles : MessyMap.TileSize;
        Position? best = null;
        var nearest = (Distance: long.MaxValue, Y: int.MaxValue, X: int.MaxValue); // the best's, the ties broken
        int left = own.Left - 1,
            right = own.Left + own.Side,
            top = own.Top - 1,
            bottom = own.Top + own.Side;
        // The centres whose lines were refused: one a point looked at, at most, the corners and each side's.
        Span<Position> refused = stackalloc Position[4 + (4 * (own.Side / step))];
        var count = 0;
        Consider(left, top, refused, ref count);
        Consider(right, top, refused, ref count);
        Consider(left, bottom, refused, ref count);
        Consider(right, bottom, refused, ref count);
        for (var along = 0; along < own.Side; along += step)
        {
            Consider(own.Left + along, top, refused, ref count);
            Consider(own.Left + along, bottom, refused, ref count);
            Consider(left, own.Top + along, refused, ref count);
            Consider(right, own.Top + along, refused, ref count);
        }
        return best;

        // The cell the point (x, y) is on kept when it's crossed and its centre is nearer than the best so far, or as
        // near and before it, and the line to it is clear; a refused line kept among the first `held` of `lines`.
        void Consider(int x, int y, Span<Position> lines, ref int held)
        {
            var point = new Position(x, y);
            if (!_map.Holds(point) || _map.Cost(kind, point) == 0)
                return;
            var centre = _map.CellCentre(point);
            var key = (Distance: Squared(centre, from), centre.Y, centre.X);
            if (key.CompareTo(nearest) >= 0 || lines[..held].Contains(centre))
                return;
            if (!Straight(_map, kind, from, centre, out _))
            {
                lines[held++] = centre;
                return;
            }
            (best, nearest) = (centre, key);
        }
    }

    /// <summary>
    /// True when the straight line from <paramref name="from"/> to <paramref name="to"/>, both points of the map, is
    /// open to the kind at <paramref name="kind"/>, with what walking it costs, <paramref name="effort"/>: the line
    /// stretch by stretch (<see cref="StepFrom"/>), each in a tile the kind crosses, through no exact corner of a tile
    /// it can't, as the search cuts no corner, nor along an edge of one. The two ends are exempt, a goal being the
    /// nearest point of its tile to a pond, say; each stands on a tile the kind crosses already. Under the Mosaic
    /// (decisions 459 and 460) the routes say whether the line passes through leaves the kind crosses alone, along
    /// their edges and through their corners as here, and clear of every map object's shape; and each stretch, a
    /// sub-tile's where a footprint stands, is in a cell the kind crosses, its effort its tile's terrain's; and no
    /// stretch but the last ends on a point of a cell the kind can't cross, rounded there to the milli-tile beside a
    /// corner, where a step may not end (<c>SetStep</c>), so what this lets a walker take, it walks (decision 460: points
    /// judged by their sub-tiles where the walk goes by them). For a kind with a body, under the Mosaic, the routes say
    /// too that the line keeps its radius off every shape, every tile it can't cross and the map's edge (decision 474),
    /// and no stretch is in a cell its radius closes.
    /// </summary>
    internal static bool Straight(MessyMap map, int kind, Position from, Position to, out long effort)
    {
        effort = 0;
        if (!map.Holds(from) || !map.Holds(to))
            return false;
        var bySubTile = map.BySubTile;
        if (!map.LineClear(kind, from, to))
            return false;
        var at = from;
        // Each stretch ends on a cell's edge or on `to`, strictly ahead: one an edge crossed, at most, and one more; a
        // sub-tile's edges where a footprint stands under the Mosaic.
        var side = bySubTile ? MessyMap.TileSize / map.SubTiles : MessyMap.TileSize;
        var most = ((Math.Abs((long)to.X - from.X) + Math.Abs((long)to.Y - from.Y)) / side) + 3;
        for (var stretches = 0; at != to; stretches++)
        {
            if (stretches > most)
                return false; // never: a guard on the loop
            Stretch(map, at, to, out var end, out var cell);
            var cost = map.CellCost(kind, cell);
            if (cost == 0)
                return false;
            effort += Math.Max(1, (long)EffortPerSpeed * cost * Rounded(Squared(end, at)));
            if (bySubTile)
            {
                // Its edges and corners the routes' line test took, leaf by leaf, exactly; but a stretch's end is
                // rounded to the milli-tile, and a line passing a closed cell's corner by under half of one ends a
                // stretch on it, a point of that cell, where `SetStep` lets no step end: the walker would stand short
                // of it asking the same line for ever. So such a line isn't open, as JPSW's corner rule has it.
                if (end != to && map.Cost(kind, end) == 0)
                    return false;
                at = end;
                continue;
            }
            int x = cell.Left / MessyMap.TileSize,
                y = cell.Top / MessyMap.TileSize;
            // Along a tile's edge: the tile on its other side too.
            if (at.X == end.X && at.X % MessyMap.TileSize == 0 && !Crosses(map, kind, x - 1, y))
                return false;
            if (at.Y == end.Y && at.Y % MessyMap.TileSize == 0 && !Crosses(map, kind, x, y - 1))
                return false;
            // Through a tile's exact corner, short of `to`: the four tiles round it.
            if (
                end != to
                && end.X % MessyMap.TileSize == 0
                && end.Y % MessyMap.TileSize == 0
                && !CornerOpen(map, kind, end.X / MessyMap.TileSize, end.Y / MessyMap.TileSize)
            )
            {
                return false;
            }
            at = end;
        }
        return true;
    }

    // True when the kind at `kind` crosses tile (x, y), or the tile is off the map, where no line goes.
    private static bool Crosses(MessyMap map, int kind, int x, int y) =>
        x < 0 || y < 0 || x >= map.Size || y >= map.Size || map.Cost(kind, x, y) != 0;

    // True when the kind at `kind` crosses the four tiles round the corner at (x, y) tiles, those of the map.
    private static bool CornerOpen(MessyMap map, int kind, int x, int y) =>
        Crosses(map, kind, x - 1, y - 1)
        && Crosses(map, kind, x, y - 1)
        && Crosses(map, kind, x - 1, y)
        && Crosses(map, kind, x, y);

    // A tick of the walk (decision 425): the unit's speed's worth of effort, spent along its route one stretch at a
    // time. A stretch it finishes puts it exactly on its end, and what's left of the tick goes on into the next; at
    // a waypoint that isn't its goal, into the next leg, with the answer it asked `_delay` ticks before (decisions 415
    // and 416), which is due as it arrives: a leg shorter than that holds the point the answer pulls on to after
    // it (`Hold`, #311), so it waits there only when the walk's slots fill that near, the answer's turns run
    // out, no line is open on, or an order's answer is still to come.
    // Mid-stretch, it stands the part of the stretch its effort left is of the whole back from the stretch's end
    // toward its start, rounded away from the end to a whole milli-tile (#112): what's left
    // counts down exactly, so nothing rounded adds up, and it's on each stretch's end at the tick the effort says,
    // never a tick early. Still walking at the tick's end, it asks the way on once its waypoint is within `_delay`
    // ticks.
    private void Step(SimId unit, ref Position position, ref Walk walk, in Mobile mobile, long now)
    {
        if (walk.Left == 0 && walk.Due == 0 && walk.Next == walk.Goal)
            return; // standing on its goal: nothing read further, nothing written
        if (walk.Due != 0 && (walk.Due < now || walk.Due - now > _delay))
            walk.Due = 0; // gone by untaken, or further off than this build asks, a file's no build wrote: asked again
        if ((uint)walk.CutsLeft > 3)
            walk = Uncut(walk); // a count no build wrote: the cut let go, it asks from `Next`
        if (walk.Left == 0)
        {
            if (!SetOff(unit, position, ref walk, mobile, now))
                return; // standing: on its goal, or waiting for the way on
        }
        else if (!Stepping(walk, mobile.Kind))
        {
            // A step it can't go on with: through a tile an edit of the map closed since it set off (decision 432),
            // or one the sim never writes, which only a load onto another map, which a test gives a load of the same
            // data, or a file no build wrote can hold (#119): off the map, more left than the whole. Let go: the unit
            // stands where it is rather than walk through the tile, and asks its way on from there; on a closed
            // tile itself, it just stands, as one does: a tile an edit closed under it was left first, this tick
            // (decision 442), so only a load, such a file, or an edit that left its kind no tile to cross leaves it
            // there. The load can't refuse the file for it: no door of Loum's lets a game's system refuse a load,
            // and `ILoadRepair` runs on a matching load alone.
            AskOn(unit, position, ref walk, mobile.Kind, now);
            return;
        }
        else if (walk.Due == now && walk.CutsLeft == 0 && walk.StepEnd == walk.Next)
        {
            // An answer due now whose point is the step's end, an order's or its own, asked as it neared its
            // waypoint: taken now, and it goes on from the step's end toward the pulled waypoint in this tick.
            Take(unit, ref walk, mobile);
        }
        var perTick = (long)EffortPerSpeed * mobile.Speed;
        var effort = perTick;
        while (effort >= walk.Left)
        {
            effort -= walk.Left;
            position = walk.StepEnd;
            walk.Left = 0;
            if (!SetOff(unit, position, ref walk, mobile, now))
                return;
        }
        walk.Left -= (int)effort;
        // Decisions 415 and 416: the way on asked `_delay` ticks before its waypoint, so it's there as it arrives; where
        // it holds points after it, a cut's, a wrap's or a short leg's, before the last, counted along them
        // (decision 469, #311).
        if (walk.Due == 0 && AskedFrom(walk) != walk.Goal && Within(walk, mobile.Kind, _delay * perTick))
        {
            walk.Due = now + _delay;
            Ask(unit, walk, mobile.Kind);
        }
        // None of the stretch walked: the tick was spent landing on its start, where the unit stands.
        if (walk.Left >= walk.Effort)
            return;
        // 0 < Left < Effort, and both ends on the map, under 2^25 milli-tiles a side: an offset times Left fits a long,
        // and the point, between the stretch's ends, an int.
        long dx = walk.StepEnd.X - walk.StepStart.X,
            dy = walk.StepEnd.Y - walk.StepStart.Y;
        position = new Position(
            walk.StepEnd.X - (int)Short(dx * walk.Left, walk.Effort),
            walk.StepEnd.Y - (int)Short(dy * walk.Left, walk.Effort)
        );
    }

    // A unit standing on `position` with no step, set off on its next one: true when it has one. On a cut's point
    // with more of it left, it walks on to the next with no search (decision 469). On its waypoint, and that not its
    // goal, it takes the way on when the answer is due this tick (decision 415), and waits there otherwise, asking now
    // when nothing is asked, which only a walk that reached the last point it holds in the tick it took its answer, or
    // a file no build wrote, leaves. On its goal it stands.
    private bool SetOff(SimId unit, Position position, ref Walk walk, in Mobile mobile, long now)
    {
        var kind = mobile.Kind;
        if (position == walk.Next && walk.CutsLeft > 0)
        {
            OnAlongCut(ref walk);
        }
        else if (position == walk.Next && position != walk.Goal)
        {
            if (walk.Due != now)
            {
                var due = walk.Due;
                walk = Standing(position) with { Goal = walk.Goal, Due = due == 0 ? now + _delay : due };
                if (due == 0)
                    Ask(unit, walk, kind);
                return false;
            }
            Take(unit, ref walk, mobile);
            // An answer that leads nowhere from here: asked of the map as it was, before an edit closed its first
            // leg (decision 432), or of another map than a load's. Its way on is asked again, of the map as it is.
            if (walk.Next == position && position != walk.Goal)
            {
                AskOn(unit, position, ref walk, kind, now);
                return false;
            }
        }
        if (position == walk.Goal)
        {
            walk = Standing(position);
            return false;
        }
        if (!SetStep(position, ref walk, kind))
        {
            AskOn(unit, position, ref walk, kind, now);
            return false;
        }
        return true;
    }

    // A walker whose way to its waypoint is cut stands where it is and asks its way on from there (decision 432):
    // the answer comes `_delay` ticks later, of the map as it is then, and it sets off again; it waits meanwhile as
    // one does on a waypoint whose way on hasn't come. An edit of the map cuts a way, the tile ahead closed since
    // the unit pulled its waypoint; so does a load onto another map, or a file no build wrote (#119). Where no
    // route leaves for its goal, known at once (Map.Reaches), it stands for good, its goal let go: on a tile its
    // kind can't cross, off the map, or cut off from a goal a wall now parts it from.
    private void AskOn(SimId unit, Position position, ref Walk walk, int kind, long now)
    {
        var goal = walk.Goal;
        walk = Standing(position);
        if (position == goal || !_map.Holds(goal) || !Reaches(position, goal, kind))
            return;
        walk.Goal = goal;
        walk.Due = now + _delay;
        Ask(unit, walk, kind);
    }

    // True when what's left of the walk to where it asks the way on from (`AskedFrom`), the stretch it's on and those
    // after it, through its waypoint and its cut's points left (decision 469), is no more than `limit` effort: the
    // unit is that near in ticks. It stops counting at the first stretch past the limit.
    private bool Within(in Walk walk, int kind, long limit)
    {
        long left = walk.Left;
        var at = walk.StepEnd;
        var cuts = (uint)walk.CutsLeft > 3 ? 0 : walk.CutsLeft;
        for (var place = 0; place <= cuts && left <= limit; place++)
        {
            var to = place == 0 ? walk.Next : CutPoint(walk, place);
            while (left <= limit && at != to)
            {
                if (!StepFrom(_map, kind, at, to, out var end, out var effort))
                    return false; // off the map: it never gets there
                left += effort;
                at = end;
            }
        }
        return left <= limit;
    }

    // The stretch from `from` toward the walk's waypoint, from a point of the map, set as the step it's on: false when
    // a point is off the map, or the stretch is in a tile the kind at `kind` can't cross, or ends on one's edge, a
    // point `TileOf` puts on that tile (#119), which an edit of the map since the waypoint was pulled (decision 432),
    // a load onto another map or a file no build wrote can ask: a waypoint the walk pulled to was reached over open
    // tiles then. What `Stepping` would refuse is never set, so the unit stands where the last step it could take
    // ended, rather than walk through the tile, or stand on its edge where no order could reach it; and asks its
    // way on from there (`AskOn`).
    private bool SetStep(Position from, ref Walk walk, int kind)
    {
        if (!_map.Holds(from) || !_map.Holds(walk.Next))
            return false;
        Stretch(_map, from, walk.Next, out _, out var cell);
        if (_map.CellCost(kind, cell) == 0)
            return false;
        if (!StepFrom(_map, kind, from, walk.Next, out var end, out var effort) || _map.Cost(kind, end) == 0)
            return false;
        walk.StepStart = from;
        walk.StepEnd = end;
        walk.Effort = effort;
        walk.Left = effort;
        return true;
    }

    /// <summary>
    /// The step from <paramref name="from"/> toward <paramref name="to"/>, both points of the map: the stretch of the
    /// straight line between them within the cell it begins in, a tile or under the Mosaic a sub-tile of a tile with
    /// a mask (decision 460), to where it leaves that cell, or to <paramref name="to"/> when that comes first
    /// (<see cref="Stretch(MessyMap, Position, Position, out Position, out Cell)"/>). Its effort is its length in
    /// milli-tiles at that cell's pace, <see cref="EffortPerSpeed"/> times what its tile's terrain costs the kind at
    /// <paramref name="kind"/>: a unit's pace is the tile under it, changing at the tile's edge (#114's rule, the
    /// user's B), a sub-tile's its tile's. Centre to centre along a row or a column that's what the search counts, twice; across a corner,
    /// the two tiles the diagonal joins, where the search counts the two beside it too, so the cheapest route is
    /// the fastest there within a few ticks a step. A tile its kind can't cross, where only an edit of the map, a
    /// load onto another one or a file no build wrote can leave a step, slows it no more than the cheapest. False
    /// when a point is off the map.
    /// </summary>
    internal static bool StepFrom(MessyMap map, int kind, Position from, Position to, out Position end, out int effort)
    {
        end = from;
        effort = 0;
        if (!map.Holds(from) || !map.Holds(to))
            return false;
        Stretch(map, from, to, out end, out var cell);
        var cost = Math.Max(1, map.CellCost(kind, cell));
        effort = (int)Math.Max(1, (long)EffortPerSpeed * cost * Rounded(Squared(end, from)));
        return true;
    }

    /// <summary>
    /// The stretch of the straight line from <paramref name="from"/> to <paramref name="to"/>, both points of the map
    /// and apart, that begins at <paramref name="from"/>: its part within one tile, <c>(x, y)</c>, to where the line
    /// leaves it, <paramref name="end"/>, or to <paramref name="to"/> when that comes first. The tile is the one
    /// <paramref name="from"/> is on, <c>(X / 1000, Y / 1000)</c>, or the one before it along an axis the line goes
    /// down on from an exact edge. The end is the first tile edge ahead, its other coordinate rounded to the nearest
    /// milli-tile; through an exact corner, the corner itself. Integers only, so the same on every machine; each
    /// stretch starts where the last one ended, so nothing rounded adds up, and the last ends on
    /// <paramref name="to"/> exactly. The stretches of a map walked by JPSW, or with no mask.
    /// </summary>
    internal static void Stretch(Position from, Position to, out Position end, out int x, out int y)
    {
        long dx = (long)to.X - from.X,
            dy = (long)to.Y - from.Y;
        x = from.X / MessyMap.TileSize;
        y = from.Y / MessyMap.TileSize;
        if (Math.Sign(dx) < 0 && from.X % MessyMap.TileSize == 0)
            x--;
        if (Math.Sign(dy) < 0 && from.Y % MessyMap.TileSize == 0)
            y--;
        end = Leave(from, to, new Cell(x * MessyMap.TileSize, y * MessyMap.TileSize, MessyMap.TileSize));
    }

    /// <summary>
    /// <see cref="Stretch(Position, Position, out Position, out int, out int)"/> of <paramref name="map"/>'s cells
    /// (decision 460): its part within the cell <paramref name="cell"/> it begins in, a tile, or under the Mosaic a
    /// sub-tile of a tile with a mask, to its first edge ahead. So a walk under the Mosaic steps through a sub-tile at
    /// a time where a footprint stands, and a point it stands on mid-step, rounded toward the step's start, is on the
    /// sub-tile it crosses, never on a blocked one beside the line.
    /// </summary>
    internal static void Stretch(MessyMap map, Position from, Position to, out Position end, out Cell cell)
    {
        cell = map.CellOf(from, (long)to.X - from.X, (long)to.Y - from.Y);
        end = Leave(from, to, cell);
    }

    // Where the straight line from `from` to `to`, apart, leaves `cell`, the one it begins in: its first edge ahead, the
    // other coordinate rounded to the nearest milli-tile, through an exact corner the corner itself; or `to` when that
    // comes first.
    private static Position Leave(Position from, Position to, Cell cell)
    {
        long dx = (long)to.X - from.X,
            dy = (long)to.Y - from.Y;
        int sx = Math.Sign(dx),
            sy = Math.Sign(dy);
        // How far the next edge ahead is along each axis, 1 to the cell's side: past `to`, there's none before it.
        var ax =
            sx > 0 ? ((long)cell.Left + cell.Side) - from.X
            : sx < 0 ? from.X - (long)cell.Left
            : long.MaxValue;
        var ay =
            sy > 0 ? ((long)cell.Top + cell.Side) - from.Y
            : sy < 0 ? from.Y - (long)cell.Top
            : long.MaxValue;
        var crossX = sx != 0 && ax < Math.Abs(dx);
        var crossY = sy != 0 && ay < Math.Abs(dy);
        if (!crossX && !crossY)
            return to;
        // Which edge the line meets first: ax / |dx| against ay / |dy|, cross-multiplied, so integers.
        var byX = crossX && (!crossY || ax * Math.Abs(dy) <= ay * Math.Abs(dx));
        var byY = crossY && (!crossX || ay * Math.Abs(dx) <= ax * Math.Abs(dy));
        return byX && byY ? new Position(from.X + (int)(sx * ax), from.Y + (int)(sy * ay)) // a corner, exactly
            : byX ? new Position(from.X + (int)(sx * ax), from.Y + (int)RoundDiv(dy * ax, Math.Abs(dx)))
            : new Position(from.X + (int)RoundDiv(dx * ay, Math.Abs(dy)), from.Y + (int)(sy * ay));
    }

    /// <summary>
    /// After a load across a data edit (<see cref="ILoadRepair"/>): each unit standing off a map made smaller, or on a
    /// tile its kind of movement can no longer cross, moved to the nearest point of the nearest tile it can, by the rule
    /// an order's point is moved by (<see cref="MessyMap.Reachable"/>), where it stands; so too, under the Mosaic, one
    /// inside a map object's shape or cut off by one from its cell's centre, but on a step it goes on with (decision
    /// 464); each kind's count said once. Every unit is asked, whatever the data changed.
    /// A unit whose kind crosses no tile of the map stands where it is, and its orders are refused, as before. A unit
    /// where it may be that walks has its goal moved where an order onto it goes, on a point its kind no longer
    /// crosses or one a shape cuts off from its cell's centre, a terrain's doing or a shape's, under the Mosaic and
    /// under JPSW alike (decision 467), uncounted; a goal walled off on open ground stays, and the walker stands, as an
    /// order there is refused. Where the edit left every route as the save's (<see cref="LoadRepairs.RoutesKept"/>), a
    /// walker keeps the way it holds, its waypoint and the points held after it, while each piece still
    /// passes the line test on the loaded map and its goal didn't move (decision 475); else it asks
    /// its way again, from the end of the step it's on when that's still open to it,
    /// else from where it stands, so no step leads it onto a tile the edit closed; it stands when no route is left. A
    /// load of the same build and data, strict or not, runs none of it: what the save holds is the sim's own.
    /// That's one search for each walker asking again, on the load's thread: about 17 µs each on a 64×64 map (decision
    /// 420's note), so some 17 ms at 1,000 walkers and 17 s at a million.
    /// </summary>
    public void Repair(LoadRepairs repairs)
    {
        ArgumentNullException.ThrowIfNull(repairs);
        var moved = new long[_map.Terrains.Kinds];
        foreach (var chunk in _walkers.Chunks)
        {
            var positions = chunk.Position;
            var walks = chunk.Walk;
            var mobiles = chunk.Mobile;
            for (var row = 0; row < positions.Length; row++)
            {
                var at = positions[row];
                var kind = mobiles[row].Kind;
                if (at == Position.Nowhere)
                    continue; // spawned in play and not yet placed: the walk's pass places it on its first tick (#108)
                // Where it goes, found once: where it is on a step it goes on with, else where an order onto it goes.
                var to = OnItsStep(at, walks[row], kind) ? at : _map.Reachable(kind, at);
                if (to == at)
                {
                    Reroute(at, ref walks[row], kind, repairs.RoutesKept);
                    continue;
                }
                if (to is not { } place)
                {
                    walks[row] = Standing(at); // its kind crosses nothing here: it stands
                    continue;
                }
                positions[row] = place;
                walks[row] = Standing(place);
                moved[kind]++;
            }
        }
        for (var kind = 0; kind < moved.Length; kind++)
        {
            if (moved[kind] > 0)
                repairs.Repaired<Position>(_map.Terrains.Name(kind), moved[kind]);
        }
    }

    // Decision 464: whether a load leaves a unit on `at` for being on a step it goes on with, `at` a point of the map
    // its kind crosses, the step's rest still clear, its ends among it (`Reroute`'s rule): it walked to the point on
    // that line, its cell's centre hidden or not. Any other stays only where an order onto its point goes, the point
    // itself.
    private bool OnItsStep(Position at, in Walk walk, int kind) =>
        _map.Holds(at)
        && _map.Cost(kind, at) != 0
        && walk.Left != 0
        && Stepping(walk, kind)
        && _map.LineClear(kind, at, walk.StepEnd);

    // A walk a data edit may have cut, from `at`, a point of the map its kind crosses: its goal moved where an order
    // onto it goes (decisions 464 and 467: every goal is asked, one on a terrain the edit closed or under a shape, or
    // a shape now between it and its cell's centre, moved, under the Mosaic and under JPSW alike; one walled off on
    // open ground stays, and the walker stands for want of a route, as an order there is refused). Where `routesKept`
    // says every route is the save's, the way it holds, its waypoint and the points held after it, is
    // kept while each piece still passes the line test, its goal unmoved (decision 475); otherwise, a cost or a
    // footprint changed or a search that keeps no tables, its waypoint is asked again of the new map, now, as an
    // order's was before the path workers, and a cut let go. On a step onto a tile
    // its kind still crosses, it walks the step out at the effort it set off with, and asks from the step's end (#112),
    // so a load keeps the tick it lands there on; a step onto a tile the edit closed, or off the map, is let go, and it
    // sets off again from `at` at the new costs. It stands when no route leads to its goal from where it would ask, or
    // its goal is off the map. So no step leads onto a tile the edit closed. What it had asked of the way on stays
    // asked when it's still asked from the same point: the answer comes on its tick, of the new map (decision 415);
    // from another point, it's asked again in time.
    private void Reroute(Position at, ref Walk walk, int kind, bool routesKept)
    {
        if (!_map.Holds(walk.Goal) || _map.Reachable(kind, walk.Goal) is not { } goal)
        {
            walk = Standing(at);
            return;
        }
        // Decision 475: the way it holds, its waypoint and the points held after it, kept while it still
        // holds, the routes and the goal where they were; what it asked from the last is asked again, on the sim's
        // first tick (AskAgain).
        if (routesKept && goal == walk.Goal && HeldWayHolds(at, ref walk, kind))
            return;
        // What it had asked is asked again with the goal as it now is, on the sim's first tick (AskAgain).
        walk.Goal = goal;
        if (walk.CutsLeft != 0)
        {
            // Decision 469: a cut that no longer holds is let go, and what it asked from the cut's last point with it:
            // the walk asks again in time, from `Next`, of the new map.
            walk = Uncut(walk) with
            {
                Due = 0,
            };
        }
        if (walk.Left == 0)
        {
            // Standing on its goal; or waiting on its waypoint for the way on, which still comes on its tick.
            if (walk.Due == 0 || at != walk.Next)
                walk = Standing(at);
            return;
        }
        // A step whose rest a shape now cuts is let go (decision 464), as one onto a tile the edit closed.
        var stepping = Stepping(walk, kind) && _map.LineClear(kind, at, walk.StepEnd);
        if (stepping && walk.Due != 0 && walk.StepEnd == walk.Next)
            return; // on the step to the point it asked from: nothing of its way is older than the answer to come
        if (NextWaypoint(stepping ? walk.StepEnd : at, walk.Goal, kind) is not { } next || (!stepping && next == at))
        {
            walk = Standing(at);
            return;
        }
        if (next != walk.Next)
            walk.Due = 0; // another waypoint: what it asked from the old one is no use, and it asks again in time
        walk.Next = next;
        if (!stepping)
            SetStep(at, ref walk, kind);
    }

    // Decision 475: whether a load keeps the way `walk` holds, a walker on a step at `at`, a point of the map its kind
    // crosses: its waypoint `Next`, a wrap's bend or a cut's point as often as a pulled turn, and the points held
    // after it, a cut's, a wrap's or a short leg's (#311). Kept when every piece it has left to walk with no search,
    // from where it goes on (the end of the step it's on when it goes on with that step, else `at`) to `Next` and
    // through each held point, still passes the line test (`Straight`) on the loaded map. Called only where the route
    // tables are the save's, whose hash covers costs and the sub-tiles footprints block but not a shape itself: the
    // line test is what finds a map object's shape moved or grown across a held piece with no sub-tile flipped, a
    // footprint edit under `--watch`, and, once units have one (#172), a radius changed. Where the step's rest is cut
    // but the line to `Next` holds, it sets off again from `at`, as a re-pulled walk does. The cut's settings aren't
    // asked: a held cut walks out as it was made, the next turn cut as the loaded data says. A load across builds with
    // the same data keeps held points too: a change of what `Walk`'s fields mean bumps its [State] version, a save
    // format change, so the points mean the same to every build that loads them. False changes nothing, and the walk
    // is pulled afresh.
    private bool HeldWayHolds(Position at, ref Walk walk, int kind)
    {
        if (walk.Left == 0 || (uint)walk.CutsLeft > 3)
            return false; // standing, or a count no build wrote: as before, it pulls afresh
        var stepping = Stepping(walk, kind) && _map.LineClear(kind, at, walk.StepEnd);
        if (!stepping && at == walk.Next)
            return false; // nothing left to walk to `Next`: pulled afresh
        var from = stepping ? walk.StepEnd : at;
        if (!Straight(_map, kind, from, walk.Next, out _))
            return false;
        for (var place = 1; place <= walk.CutsLeft; place++)
        {
            var to = CutPoint(walk, place);
            if (!Straight(_map, kind, place == 1 ? walk.Next : CutPoint(walk, place - 1), to, out _))
                return false;
        }
        return stepping || SetStep(at, ref walk, kind);
    }

    // The squared distance between two points, in milli-tiles.
    private static long Squared(Position a, Position b)
    {
        long dx = a.X - b.X,
            dy = a.Y - b.Y;
        return (dx * dx) + (dy * dy);
    }

    /// <summary>The square root of <paramref name="squared"/> rounded to the nearest: past r + 0.5 when the value is past r² + r.</summary>
    internal static long Rounded(long squared)
    {
        var root = SquareRoot(squared);
        return squared - (root * root) > root ? root + 1 : root;
    }

    // `value / by` rounded away from zero, `by` more than 0: how far short of a step's end a unit stands, so it's on
    // the end only once it has spent the step's whole effort.
    private static long Short(long value, long by) => value >= 0 ? (value + by - 1) / by : -((-value + by - 1) / by);

    // `value / by` rounded to the nearest, halves away from zero, `by` more than 0: where a line crosses a tile's edge.
    private static long RoundDiv(long value, long by) =>
        value >= 0 ? (value + (by / 2)) / by : -((-value + (by / 2)) / by);

    /// <summary>The integer square root of <paramref name="value"/>, floored (D1: no floating point in the sim): Newton's method from above.</summary>
    internal static long SquareRoot(long value)
    {
        if (value < 2)
            return value;
        var root = 1L << ((System.Numerics.BitOperations.Log2((ulong)value) / 2) + 1);
        while (true)
        {
            var better = (root + (value / root)) / 2;
            if (better >= root)
                return root;
            root = better;
        }
    }

    // The tick's orders that changed nothing, each rejected in the order it ran: one its unit's pass refused, for
    // that; one no unit took, for a unit that isn't mobile, or none with the id. They come after the tick's
    // rejections of a point, published as each order ran, before any system.
    private void RejectRefused(ReadOnlySpan<(long Unit, int Order)> byUnit)
    {
        var pending = 0;
        for (var i = 0; i < _count; i++)
        {
            if (_orders[i].Outcome == Pending)
                pending++;
        }
        if (pending > 0)
            MarkStill(byUnit);
        for (var i = 0; i < _count; i++)
        {
            var outcome = _orders[i].Outcome;
            if (outcome == Taken)
                continue;
            if (outcome == Pending)
                outcome = (int)MoveRefusal.NoSuchUnit;
            _rejections.Reject(_orders[i].Stamp, outcome);
            // Decision 513: the move job its handler gave ends with it, cancelled; a unit that isn't alive got none.
            if (outcome != (int)MoveRefusal.NoSuchUnit)
            {
                _assigning.Cancel<MoveJob>(_orders[i].Unit);
                _spawning.Remove<OrderWalk>(_orders[i].Unit); // the walk it goes on with, as a refused order leaves it
            }
        }
    }

    // The orders no living mobile unit took whose unit is a living one that isn't mobile, marked `NotMobile`: one pass
    // over those units for the whole tick (#108), each looked up among the tick's orders, where each such order once
    // scanned them all. No unit index exists (decision 374's note).
    private void MarkStill(ReadOnlySpan<(long Unit, int Order)> byUnit)
    {
        foreach (var chunk in _still.Chunks)
        {
            foreach (var id in chunk.SimId)
            {
                for (var i = FirstOf(byUnit, id.Value); i < byUnit.Length && byUnit[i].Unit == id.Value; i++)
                {
                    ref var order = ref _orders[byUnit[i].Order];
                    if (order.Outcome == Pending)
                        order.Outcome = (int)MoveRefusal.NotMobile;
                }
            }
        }
    }

    // The first place among `byUnit`, sorted by unit, whose unit isn't below `unit`: where its orders start, if any.
    private static int FirstOf(ReadOnlySpan<(long Unit, int Order)> byUnit, long unit)
    {
        int low = 0,
            high = byUnit.Length;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (byUnit[middle].Unit < unit)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }
}
