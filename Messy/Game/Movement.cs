using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;

namespace Messy.Game;

/// <summary>
/// Where a unit is, in milli-tiles ("Space and the map"): integers only, its tile <c>(X / 1000, Y / 1000)</c>. Every
/// <c>mobile</c> unit has one. A presenter reads it through a watcher's query, with the unit's <see cref="SimId"/>.
/// </summary>
/// <param name="X">Milli-tiles along the map's x.</param>
/// <param name="Y">Milli-tiles along the map's y.</param>
[State]
public record struct Position(int X, int Y);

/// <summary>
/// Where a unit walks (decision 416): its goal, and its next waypoint on the cheapest route there, which it asks for
/// again each time it reaches one; and the step it's on, from one tile's centre to the next, at the pace the search
/// costs it (decision 425). A unit standing still has every point where it stands and no effort left. One plain value
/// with no route to go stale: 32 bytes, the 16 decision 416 counts, the step's end, and its effort.
/// </summary>
/// <remarks>
/// Effort is what a step costs to walk: its length in milli-tiles times its <see cref="Pace"/>, the effort a milli-tile
/// of it costs, which is twice what the search counts it (decision 420): a straight step twice its two tiles' costs
/// added, a diagonal its four tiles' added, a step within one tile four times its cost. So a straight step on terrain
/// costing 1 is 4,000, a route's effort is twice its cost, and a unit of speed <c>s</c> has <c>4 s</c> a tick.
/// </remarks>
[State(Version = 2)] // decision 421: `Left` was milli-tiles before m3a, effort now
public struct Walk
{
    /// <summary>Where it's sent, in milli-tiles.</summary>
    public Position Goal;

    /// <summary>
    /// Where it walks straight to now, in milli-tiles: the centre of the next tile its route turns or stops at, or
    /// the goal itself on the last leg.
    /// </summary>
    public Position Next;

    /// <summary>
    /// Where the step it's on ends, in milli-tiles: the centre of the next tile on the way to <see cref="Next"/>, or
    /// <see cref="Next"/> itself on the step to its tile.
    /// </summary>
    public Position StepEnd;

    /// <summary>
    /// The effort left to <see cref="StepEnd"/>: the step's length when the unit set off on it, rounded, times its
    /// <see cref="Pace"/>, less what it spent each tick since. The walk counts down this, so a unit lands on each tile's
    /// centre at the tick its pace says, whatever rounding its position took on the way. 0 standing.
    /// </summary>
    public int Left;

    /// <summary>The effort a milli-tile of the step costs (decision 425): 4 on a straight step of terrain costing 1.</summary>
    public int Pace;
}

/// <summary>A unit's speed and its kind of movement (<c>mobile</c>): from the data, never changed.</summary>
[Fixed]
public struct Mobile
{
    /// <summary>Milli-tiles per tick on a terrain costing 1, more than 0.</summary>
    public int Speed;

    /// <summary>
    /// How it moves (decision 425): its kind's place among those the data's terrains list
    /// (<see cref="MessyTerrains.Moves"/>). A place, not a <c>Ref</c> (S1b): a kind is no entry of the data, and this is
    /// baked again from the data on every build and load, never saved.
    /// </summary>
    public int Moves;
}

/// <summary>
/// Messy's first command (decision 374): the player sends <paramref name="Unit"/> to <paramref name="To"/>, the point
/// clicked, in milli-tiles, converted once on the clicking machine. Sent with <c>sim.Send(player, new MoveUnit(...))</c>,
/// it runs first in the next tick: a point on a tile the unit can't cross goes to the nearest one it can, and the unit
/// takes the cheapest route there; a unit that isn't a living <c>mobile</c> one, a point off the map or one no route
/// leads to is a <see cref="CommandRejected"/> with a <see cref="MoveRefusal"/>, and changes nothing.
/// </summary>
/// <param name="Unit">The unit, by its stable id.</param>
/// <param name="To">The point, in milli-tiles.</param>
public readonly record struct MoveUnit(SimId Unit, Position To);

/// <summary>Why a <see cref="MoveUnit"/> was rejected: a <see cref="CommandRejected.Reason"/>, as an int.</summary>
public enum MoveRefusal
{
    /// <summary>The point is off the map.</summary>
    OffMap = 1,

    /// <summary>No tile of the map is walkable: none any kind of movement in use crosses, or none the unit's kind does.</summary>
    NoWalkableTile = 2,

    /// <summary>No living unit has that id.</summary>
    NoSuchUnit = 3,

    /// <summary>The unit isn't <c>mobile</c>.</summary>
    NotMobile = 4,

    /// <summary>No route leads from where the unit stands to the point (decision 425): the unit stays as it was.</summary>
    Unreachable = 5,
}

/// <summary>Every mobile unit: where it is and where it walks.</summary>
[Read<SimId>, Write<Position>, Write<Walk>, Read<Mobile>]
internal readonly partial struct WalkerQuery;

/// <summary>Every unit that isn't mobile: what a rejected order is told apart by.</summary>
[Read<SimId>, Without<Mobile>]
internal readonly partial struct StillQuery;

/// <summary>
/// Messy's systems and the map they share (decisions 411 and 412): what a new game and a load both call, in the same
/// order, before the first tick.
/// </summary>
public static class MessySystems
{
    /// <summary>
    /// Adds Messy's systems to <paramref name="sim"/>: the map, generated from the sim's seed on a stream of its own,
    /// with the start's units placed on it; then the walk, which runs <see cref="MoveUnit"/> on a path grid per kind of
    /// movement the data's units move by. Returns the map, which a presenter builds its tile map from.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The data has no map, or lacks a terrain the generator gives tiles, or the map has fewer walkable tiles than mobile units.</exception>
    public static MessyMap Add(Sim sim, GameData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var size = data.Settings<MapSettings>().Size;
        if (size < 1)
            throw new InvalidOperationException("The data has no map: write `map: { size: 64 }`.");
        var terrains = MessyTerrains.Of(data);
        return Add(sim, setup => MessyMap.Generate(terrains, (int)size, setup.Random));
    }

    /// <summary>As <see cref="Add(Sim, GameData)"/>, on an exact grid a test made (decision 412): no word of the data.</summary>
    internal static MessyMap Add(Sim sim, MessyMap map) => Add(sim, _ => map);

    private static MessyMap Add(Sim sim, Func<SystemSetup, MessyMap> map)
    {
        ArgumentNullException.ThrowIfNull(sim);
        Mapping? mapping = null;
        sim.Add(setup => mapping = new Mapping(setup, map(setup)));
        var made = mapping!.Map; // !: Add ran the factory
        sim.Add(setup => new Walking(setup, made));
        return made;
    }
}

/// <summary>
/// The map's system (decision 412): made with the sim, it generates the map from its own stream, then places the start's
/// mobile units on it, in <see cref="SimId"/> order, from the same stream (Messy's rule). A load makes it again, the
/// same map from the same seed and no unit yet to place, then writes the save over it. It does nothing in a tick.
/// </summary>
internal sealed class Mapping : ISystem
{
    /// <summary>The map, a presenter's too.</summary>
    [NotSimState("fixed at setup: generated again from the seed by a load")]
    internal MessyMap Map { get; }

    internal Mapping(SystemSetup setup, MessyMap map)
    {
        Map = map;
        using var walkers = WalkerQuery.Build(setup.World);
        var count = 0;
        foreach (var chunk in walkers)
            count += chunk.Count;
        if (count == 0)
            return; // a load's: its units come from the save
        var ids = new long[count];
        var at = 0;
        foreach (var chunk in walkers)
        {
            foreach (var id in chunk.SimId)
                ids[at++] = id.Value;
        }
        Array.Sort(ids);
        var starts = map.Starts(count, setup.Random); // drawn once, outside any loop over rows
        foreach (var chunk in walkers)
        {
            var units = chunk.SimId;
            var positions = chunk.Position;
            var walks = chunk.Walk;
            for (var row = 0; row < units.Length; row++)
            {
                var start = starts[Array.BinarySearch(ids, units[row].Value)];
                positions[row] = start;
                walks[row] = Walking.Standing(start);
            }
        }
    }

    /// <inheritdoc/>
    public void Run(in Tick tick) { }
}

/// <summary>
/// The walk (decisions 374, 411, 416 and 425), and <see cref="MoveUnit"/>'s handler. An order is checked when it runs,
/// first in the tick: a point off the map is rejected. The walk's pass then gives each order to its unit, a later
/// order replacing an earlier one: the point moved to the nearest tile the unit's kind of movement crosses, and the
/// first waypoint asked of that kind's path grid; an order no route answers is rejected and changes nothing, as is
/// one whose unit isn't a living mobile one. Then each walker spends its tick's effort along its route, one step at a
/// time from tile centre to tile centre, each at the pace the search costs it; what a step leaves of the tick goes on
/// into the next, and at a waypoint that isn't its goal into the next leg, asked there (<see cref="NextWaypoint"/>).
/// It stops exactly on its goal. No route is kept: a load asks again, of the same map. Nothing weighs an order against
/// a unit's own goals (decision 413). A load across a data edit moves a unit standing where its kind can no longer go
/// to the nearest tile it can cross, and has every other walker ask its way again (<see cref="Repair"/>).
/// </summary>
internal sealed partial class Walking : ISystem, ICommandHandler<MoveUnit>, ILoadRepair
{
    // What became of an order of this tick: not looked at yet, taken by its unit (or replaced by a later one), or
    // the refusal it's rejected for once the pass has run.
    private const int Pending = 0,
        Taken = -1;

    /// <summary>The effort a tick at speed 1 gives: a straight step on terrain costing 1 is 4 effort a milli-tile (<see cref="Walk"/>).</summary>
    internal const int EffortPerSpeed = 4;

    private readonly MessyMap _map;
    private readonly WalkerQuery _walkers;
    private readonly StillQuery _still;
    private readonly CommandRejections _rejections;

    [NotSimState("fixed at setup: a path grid per kind of movement in use, made from the map")]
    private readonly PathGrid?[] _grids;

    private readonly bool _walkable; // whether any kind of movement in use crosses any tile of the map

    [NotSimState("scratch: this tick's orders, empty between ticks")]
    private (SimId Unit, Position To, CommandStamp Stamp, int Outcome)[] _orders = new (
        SimId,
        Position,
        CommandStamp,
        int
    )[16];

    [NotSimState("scratch: the orders' places sorted by unit, empty between ticks")]
    private (long Unit, int Order)[] _byUnit = new (long, int)[16];

    [NotSimState("scratch: how many orders this tick, 0 between ticks")]
    private int _count;

    internal Walking(SystemSetup setup, MessyMap map)
    {
        _map = map;
        _walkers = WalkerQuery.Build(setup.World);
        _still = StillQuery.Build(setup.World);
        _rejections = setup.Rejections();
        // Decision 425: one grid per kind of movement some unit moves by, each a copy of what the map costs it.
        _grids = new PathGrid?[map.Terrains.Moves.Count];
        for (var moves = 0; moves < _grids.Length; moves++)
        {
            if (!map.Terrains.Used(moves))
                continue;
            var costs = map.Costs(moves);
            _grids[moves] = setup.PathGrid(map.Size, map.Size, costs);
            _walkable |= costs.AsSpan().IndexOfAnyExcept((byte)0) >= 0;
        }
        setup.Handle(this);
    }

    /// <inheritdoc/>
    public void Handle(in Tick tick, in Command<MoveUnit> command)
    {
        if (!_map.Holds(command.Value.To))
        {
            _rejections.Reject(command.Stamp, (int)MoveRefusal.OffMap);
            return;
        }
        if (!_walkable)
        {
            _rejections.Reject(command.Stamp, (int)MoveRefusal.NoWalkableTile);
            return;
        }
        if (_count == _orders.Length)
        {
            Array.Resize(ref _orders, _orders.Length * 2);
            Array.Resize(ref _byUnit, _byUnit.Length * 2);
        }
        _orders[_count] = (command.Value.Unit, command.Value.To, command.Stamp, Pending);
        _byUnit[_count] = (command.Value.Unit.Value, _count);
        _count++;
    }

    /// <inheritdoc/>
    public void Run(in Tick tick)
    {
        var byUnit = _byUnit.AsSpan(0, _count);
        // D5: by unit, then by the order's place among the tick's, (tick, player, sequence): the last is the one kept.
        byUnit.Sort(static (a, b) => a.Unit != b.Unit ? a.Unit.CompareTo(b.Unit) : a.Order.CompareTo(b.Order));
        foreach (var chunk in _walkers)
        {
            var units = chunk.SimId;
            var positions = chunk.Position;
            var walks = chunk.Walk;
            var mobiles = chunk.Mobile;
            for (var row = 0; row < positions.Length; row++)
            {
                if (byUnit.Length > 0)
                    Give(byUnit, units[row], positions[row], ref walks[row], mobiles[row].Moves);
                Step(ref positions[row], ref walks[row], mobiles[row]);
            }
        }
        if (_count == 0)
            return;
        RejectRefused();
        _count = 0;
    }

    // The tick's last order for `unit`, if any, given to it: its goal, its first waypoint on the way there, and the
    // first step toward it.
    private void Give(
        ReadOnlySpan<(long Unit, int Order)> byUnit,
        SimId unit,
        Position position,
        ref Walk walk,
        int moves
    )
    {
        int low = 0,
            high = byUnit.Length - 1,
            last = -1;
        while (low <= high) // the last place holding the unit
        {
            var middle = low + ((high - low) / 2);
            if (byUnit[middle].Unit <= unit.Value)
            {
                if (byUnit[middle].Unit == unit.Value)
                    last = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }
        if (last < 0)
            return;
        for (var i = last; i >= 0 && byUnit[i].Unit == unit.Value; i--)
            _orders[byUnit[i].Order].Outcome = Taken; // a unit's earlier orders are replaced, not rejected
        ref var order = ref _orders[byUnit[last].Order];
        if (_map.Reachable(moves, order.To) is not { } goal)
        {
            order.Outcome = (int)MoveRefusal.NoWalkableTile; // its kind crosses no tile at all
            return;
        }
        if (NextWaypoint(position, goal, moves) is not { } next)
        {
            order.Outcome = (int)MoveRefusal.Unreachable; // decision 425: refused, and the unit goes on as it was
            return;
        }
        if (next == position)
        {
            walk = Standing(position); // sent to where it stands
            return;
        }
        var under = walk; // the step it's on, if it walks
        walk.Goal = goal;
        walk.Next = next;
        SetStep(position, ref walk, moves); // both points on the map: NextWaypoint answered
        // The step it's on, when the new route's first is the same, goes on with what's left of it: an order to the
        // same goal each tick, or to another the same way, takes nothing off what it walked, however it was rounded.
        if (under.Left > 0 && under.StepEnd == walk.StepEnd)
        {
            walk.Left = under.Left;
            walk.Pace = under.Pace;
        }
    }

    /// <summary>A unit standing at <paramref name="at"/>: every point there, and no effort left.</summary>
    internal static Walk Standing(Position at) =>
        new()
        {
            Goal = at,
            Next = at,
            StepEnd = at,
        };

    /// <summary>
    /// Decision 416's <c>next_waypoint(grid, from, goal)</c>: where a unit at <paramref name="from"/>, moving by the kind
    /// at place <paramref name="moves"/>, walks straight to next on the cheapest route to <paramref name="goal"/>, both
    /// points on the map. The centre of the next tile the route turns or stops at; <paramref name="goal"/> itself on
    /// the last leg, and on its own tile; null when no route leads there, the kind has no grid, or a point is off the
    /// map, where a load onto a smaller map can leave a unit. A pure function of the map and the two points: a load
    /// asks again and gets the same answer.
    /// </summary>
    internal Position? NextWaypoint(Position from, Position goal, int moves)
    {
        if ((uint)moves >= (uint)_grids.Length || _grids[moves] is not { } grid)
            return null;
        if (!_map.Holds(from) || !_map.Holds(goal))
            return null;
        var end = _map.TileOf(goal);
        var next = grid.NextWaypoint(_map.TileOf(from), end);
        return next == PathGrid.NoTile ? null
            : next == end ? goal
            : MessyMap.Centre(next % _map.Size, next / _map.Size);
    }

    // A tick of the walk (decision 425): the unit's speed's worth of effort, spent along its route one step at a time.
    // A step it finishes puts it exactly on its end, and what's left of the tick goes on into the next step, at that
    // step's pace; at a waypoint that isn't its goal it asks there for the next one (decision 416), an answer that comes
    // at once until m3b's workers, and goes on in the same tick. No route from there, which only a load onto another
    // map can make, and it stands. Mid-step, it stands as far from the step's end as the effort left says, along the
    // line from where it is, rounded up to a whole milli-tile: what's left counts down exactly, so nothing rounded adds
    // up, and it's on each tile's centre at the tick its pace says, never a tick early.
    private void Step(ref Position position, ref Walk walk, in Mobile mobile)
    {
        if (walk.Left == 0)
            return; // standing
        if (!_map.Holds(walk.StepEnd))
        {
            // A load onto a smaller map, which only a test gives a load of the same data: its step is gone.
            walk = Standing(position);
            return;
        }
        var effort = (long)EffortPerSpeed * mobile.Speed;
        while (effort >= walk.Left)
        {
            effort -= walk.Left;
            position = walk.StepEnd;
            if (position == walk.Goal)
            {
                walk = Standing(position);
                return;
            }
            if (position == walk.Next)
            {
                if (NextWaypoint(position, walk.Goal, mobile.Moves) is not { } next || next == position)
                {
                    walk = Standing(position);
                    return;
                }
                walk.Next = next;
            }
            if (!SetStep(position, ref walk, mobile.Moves))
            {
                walk = Standing(position);
                return;
            }
        }
        walk.Left -= (int)effort;
        long dx = walk.StepEnd.X - position.X,
            dy = walk.StepEnd.Y - position.Y;
        var length = SquareRoot((dx * dx) + (dy * dy));
        var along = (long)walk.Pace * length; // the effort from here to the step's end
        if (walk.Left >= along)
            return; // it walked less than rounding moves it: it stands, its effort spent all the same
        position = new Position(
            walk.StepEnd.X - (int)Short(dx * walk.Left, along),
            walk.StepEnd.Y - (int)Short(dy * walk.Left, along)
        );
    }

    // The step from `from` toward the walk's waypoint, from a point of the map: to the centre of the next tile along
    // the leg, a row, a column or a diagonal, or to the waypoint itself on the step to its tile, and to the goal on the
    // last one. Paced as the search costs it (decision 420), its tiles as they cost the unit's kind: a straight step
    // twice its two tiles' costs added, a diagonal its four's (the two it joins and the two beside it), a step within
    // one tile, from an off-centre point to the goal on it, four times that tile's. An off-centre first or last step is
    // the part of the step it belongs to. A tile its kind can no longer cross, where only a load onto another map can
    // leave a step, slows it no more than the cheapest. False when a point is off the map.
    private bool SetStep(Position from, ref Walk walk, int moves)
    {
        var to = walk.Next;
        if (!_map.Holds(from) || !_map.Holds(to))
            return false;
        int x = from.X / MessyMap.TileSize,
            y = from.Y / MessyMap.TileSize,
            tx = to.X / MessyMap.TileSize,
            ty = to.Y / MessyMap.TileSize;
        int sx = Math.Sign(tx - x),
            sy = Math.Sign(ty - y);
        int nx = x + sx,
            ny = y + sy;
        walk.StepEnd = nx == tx && ny == ty ? to : MessyMap.Centre(nx, ny);
        walk.Pace =
            sx == 0 && sy == 0 ? 4 * CostAt(moves, x, y)
            : sx != 0 && sy != 0
                ? CostAt(moves, x, y) + CostAt(moves, nx, ny) + CostAt(moves, nx, y) + CostAt(moves, x, ny)
            : 2 * (CostAt(moves, x, y) + CostAt(moves, nx, ny));
        // At least one: the step's end isn't where it stands, and a tile costs at least 1.
        walk.Left = (int)Math.Max(1, walk.Pace * Rounded(Squared(walk.StepEnd, from)));
        return true;
    }

    // What tile (x, y), of the map, costs the kind at `moves` to cross, 1 at least.
    private int CostAt(int moves, int x, int y) => Math.Max(1, _map.Cost(moves, x, y));

    /// <summary>
    /// After a load across a data edit (<see cref="ILoadRepair"/>): each unit standing off a map made smaller, or on a
    /// tile its kind of movement can no longer cross, moved to the nearest point of the nearest tile it can, by the rule
    /// an order's point is moved by (<see cref="MessyMap.Reachable"/>), where it stands; each kind's count said once.
    /// A unit whose kind crosses no tile of the map stands where it is, and its orders are refused, as before. A unit
    /// where it may be that walks asks its way again from there, so no step leads it onto a tile the edit closed, and
    /// stands when no route is left.
    /// </summary>
    public void Repair(LoadRepairs repairs)
    {
        ArgumentNullException.ThrowIfNull(repairs);
        var moved = new long[_grids.Length];
        foreach (var chunk in _walkers)
        {
            var positions = chunk.Position;
            var walks = chunk.Walk;
            var mobiles = chunk.Mobile;
            for (var row = 0; row < positions.Length; row++)
            {
                var at = positions[row];
                var moves = mobiles[row].Moves;
                if (_map.Holds(at) && _map.Cost(moves, at) != 0)
                {
                    Reroute(at, ref walks[row], moves);
                    continue;
                }
                if (_map.Reachable(moves, at) is not { } to)
                {
                    walks[row] = Standing(at); // its kind crosses nothing here: it stands
                    continue;
                }
                positions[row] = to;
                walks[row] = Standing(to);
                moved[moves]++;
            }
        }
        for (var moves = 0; moves < moved.Length; moves++)
        {
            if (moved[moves] > 0)
                repairs.Repaired<Position>(_map.Terrains.Moves[moves], moved[moves]);
        }
    }

    // A walk a data edit may have cut, from `at`, a point of the map its kind crosses: its waypoint asked again of the
    // new map, as an order's is, and its first step set from there at the new costs; it stands when no route leads to
    // its goal, or its goal is off the map. So no step leads onto a tile the edit closed, and a step's effort a build
    // counted otherwise is counted again.
    private void Reroute(Position at, ref Walk walk, int moves)
    {
        if (walk.Left == 0 || !_map.Holds(walk.Goal))
        {
            walk = Standing(at);
            return;
        }
        if (NextWaypoint(at, walk.Goal, moves) is not { } next || next == at)
        {
            walk = Standing(at);
            return;
        }
        var under = walk;
        walk.Next = next;
        SetStep(at, ref walk, moves);
        // The same step at the same pace goes on with what's left of it, as an order's does: no tick lost to the
        // position's rounding. Never more than the step costs from here, whatever the file says.
        if (under.StepEnd == walk.StepEnd && under.Pace == walk.Pace && under.Left > 0 && under.Left <= walk.Left)
            walk.Left = under.Left;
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
    private void RejectRefused()
    {
        for (var i = 0; i < _count; i++)
        {
            var outcome = _orders[i].Outcome;
            if (outcome == Taken)
                continue;
            if (outcome == Pending)
                outcome = (int)(IsStill(_orders[i].Unit) ? MoveRefusal.NotMobile : MoveRefusal.NoSuchUnit);
            _rejections.Reject(_orders[i].Stamp, outcome);
        }
    }

    // True when `unit` is a living unit that isn't mobile.
    private bool IsStill(SimId unit)
    {
        foreach (var chunk in _still)
        {
            foreach (var id in chunk.SimId)
            {
                if (id == unit)
                    return true;
            }
        }
        return false;
    }
}
