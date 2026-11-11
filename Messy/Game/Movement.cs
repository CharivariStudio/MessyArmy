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
/// again each time it reaches one; and the step it's on, from one tile to the next, with the effort the search counts
/// it (decision 425). A unit standing still has every point where it stands and no effort. One plain value with no
/// route to go stale: 40 bytes, the 16 decision 416 counts, the step's two ends, its effort and what's left of it.
/// </summary>
/// <remarks>
/// Effort is what a step costs to walk, twice what the search counts it (decision 420), to keep whole numbers: a
/// straight step, 1,000 milli-tiles, at twice its two tiles' costs added a milli-tile, a diagonal, 1,414, at its four
/// tiles' added, and a step within one tile its length at four times that tile's cost. So a straight step on terrain
/// costing 1 is 4,000, a route's effort centre to centre is twice its cost, and a unit of speed <c>s</c> has
/// <c>4 s</c> a tick. A step from or to a point off its tile's centre is its length at its step's pace (#112).
/// </remarks>
[State(Version = 3)] // decision 421: `Left` was milli-tiles before m3a; #112 adds the step's start and its effort
public struct Walk
{
    /// <summary>Where it's sent, in milli-tiles.</summary>
    public Position Goal;

    /// <summary>
    /// Where it walks straight to now, in milli-tiles: the centre of the next tile its route turns or stops at, or
    /// the goal itself on the last leg.
    /// </summary>
    public Position Next;

    /// <summary>Where the step it's on began, in milli-tiles: a tile's centre, or the point it set off from.</summary>
    public Position StepStart;

    /// <summary>
    /// Where the step it's on ends, in milli-tiles: the centre of the next tile on the way to <see cref="Next"/>, or
    /// <see cref="Next"/> itself on the step to its tile.
    /// </summary>
    public Position StepEnd;

    /// <summary>
    /// The effort left to <see cref="StepEnd"/>: the step's <see cref="Effort"/>, less what the unit spent each tick
    /// since it set off. The walk counts down this, so a unit lands on each tile's centre at the tick the step's effort
    /// says, and stands that part of the way back from <see cref="StepEnd"/> to <see cref="StepStart"/>. 0 standing.
    /// </summary>
    public int Left;

    /// <summary>
    /// The step's effort, set when the unit set off on it (decision 425): from a tile's centre to the next's, what the
    /// search counts it, twice, 4,000 on a straight step of terrain costing 1; from or to a point off a centre, its
    /// length at that pace.
    /// </summary>
    public int Effort;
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
/// first waypoint asked of that kind's path grid, from the end of the step the unit is on, which it walks out first;
/// an order no route answers is rejected and changes nothing, as is one whose unit isn't a living mobile one. Then
/// each walker spends its tick's effort along its route, one step at a time from tile to tile, each the effort the
/// search counts it; what a step leaves of the tick goes on into the next, and at a waypoint that isn't its goal into
/// the next leg, asked there (<see cref="NextWaypoint"/>). It stops exactly on its goal. No route is kept: a load asks
/// again, of the same map. Nothing weighs an order against a unit's own goals (decision 413). A load across a data
/// edit moves a unit standing where its kind can no longer go to the nearest tile it can cross, and has every other
/// walker ask its way again (<see cref="Repair"/>).
/// </summary>
internal sealed partial class Walking : ISystem, ICommandHandler<MoveUnit>, ILoadRepair
{
    // What became of an order of this tick: not looked at yet, taken by its unit (or replaced by a later one), or
    // the refusal it's rejected for once the pass has run.
    private const int Pending = 0,
        Taken = -1;

    /// <summary>
    /// The effort a tick at speed 1 gives, and a milli-tile of terrain costing 1 takes: a straight step on it is twice
    /// what the search counts it (decision 420's scale, <see cref="PathGrid.Straight"/> a tile's two costs) over a
    /// tile's milli-tiles, 4 (<see cref="Walk"/>).
    /// </summary>
    internal const int EffortPerSpeed = 2 * 2 * PathGrid.Straight / MessyMap.TileSize;

    // A diagonal step's length in milli-tiles, centre to centre: √2 tiles, rounded.
    private const long DiagonalLength = 1_414;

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

    // The tick's last order for `unit`, if any, given to it: its goal, and its first waypoint on the way there. A unit
    // part-way through a step walks it out first, at its effort, and the route is asked from its end (#112): the same
    // order given again each tick lands it on each tile's centre at the tick one order would. A unit standing, or at
    // the very start of a step, sets off from where it stands.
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
        var midStep = MidStep(walk, moves);
        if (NextWaypoint(midStep ? walk.StepEnd : position, goal, moves) is not { } next)
        {
            order.Outcome = (int)MoveRefusal.Unreachable; // decision 425: refused, and the unit goes on as it was
            return;
        }
        if (midStep)
        {
            // Its step walked out, it goes on from there: to the goal when that's the step's end, or toward `next`.
            walk.Goal = goal;
            walk.Next = next;
            return;
        }
        if (next == position)
        {
            walk = Standing(position); // sent to where it stands
            return;
        }
        walk.Goal = goal;
        walk.Next = next;
        SetStep(position, ref walk, moves); // both points on the map: NextWaypoint answered
    }

    // True when the unit is part-way through a step it can finish: some of its effort spent and some left, both its
    // ends on the map, the tile it ends on one its kind crosses, and on a diagonal the two tiles beside it too, as the
    // search wants them. Not at a step's very start, where the unit stands on its tile's centre or the point it set
    // off from; nor on a step a load across a data edit closed, or one off a map made smaller, which a repair sets off
    // again from where the unit stands.
    private bool MidStep(in Walk walk, int moves)
    {
        if (walk.Left <= 0 || walk.Left >= walk.Effort || !_map.Holds(walk.StepStart) || !_map.Holds(walk.StepEnd))
            return false;
        int x = walk.StepStart.X / MessyMap.TileSize,
            y = walk.StepStart.Y / MessyMap.TileSize,
            ex = walk.StepEnd.X / MessyMap.TileSize,
            ey = walk.StepEnd.Y / MessyMap.TileSize;
        if (Math.Abs(ex - x) > 1 || Math.Abs(ey - y) > 1)
            return false; // no step of the walk's is longer: a forged file's
        return _map.Cost(moves, ex, ey) != 0
            && (x == ex || y == ey || (_map.Cost(moves, ex, y) != 0 && _map.Cost(moves, x, ey) != 0));
    }

    /// <summary>A unit standing at <paramref name="at"/>: every point there, and no effort.</summary>
    internal static Walk Standing(Position at) =>
        new()
        {
            Goal = at,
            Next = at,
            StepStart = at,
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
    // A step it finishes puts it exactly on its end, and what's left of the tick goes on into the next step; at a
    // waypoint that isn't its goal it asks there for the next one (decision 416), an answer that comes at once until
    // m3b's workers, and goes on in the same tick. No route from there, which only a load onto another map can make,
    // and it stands. Mid-step, it stands the part of the step its effort left is of the whole back from the step's end
    // toward its start, rounded away from the end to a whole milli-tile (#112): what's left counts down exactly, so
    // nothing rounded adds up, and it's on each tile's centre at the tick the step's effort says, never a tick early.
    private void Step(ref Position position, ref Walk walk, in Mobile mobile)
    {
        if (walk.Left == 0)
            return; // standing
        if (!_map.Holds(walk.StepEnd) || !_map.Holds(walk.StepStart))
        {
            // A load onto a smaller map, which only a test gives a load of the same data, or a forged file: its step
            // is gone.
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
        // None of the step walked: the tick was spent landing on its start, where the unit stands. (More left than the
        // whole, which only a forged file holds, leaves it standing too, until what's left is less.)
        if (walk.Left >= walk.Effort)
            return;
        // 0 < Left < Effort, and both ends on the map, under 2^25 milli-tiles a side: an offset times Left fits a long,
        // and the point, between the step's ends, an int.
        long dx = walk.StepEnd.X - walk.StepStart.X,
            dy = walk.StepEnd.Y - walk.StepStart.Y;
        position = new Position(
            walk.StepEnd.X - (int)Short(dx * walk.Left, walk.Effort),
            walk.StepEnd.Y - (int)Short(dy * walk.Left, walk.Effort)
        );
    }

    // The step from `from` toward the walk's waypoint, from a point of the map: to the centre of the next tile along
    // the leg, a row, a column or a diagonal, or to the waypoint itself on the step to its tile, and to the goal on the
    // last one. From a tile's centre to the next's, its effort is what the search counts it (decision 420), twice, in
    // its scale, its tiles as they cost the unit's kind: a straight step its two tiles' costs added times 2,000, a
    // diagonal its four's (the two it joins and the two beside it) times 1,414. So centre to centre, a route's effort
    // is twice its cost, and the cheapest is exactly the fastest. From or to a point off its tile's centre (#112), it's
    // its length in milli-tiles at that step's pace, what a milli-tile of the whole step takes, so the unit keeps a
    // steady speed for its terrain. The search counts no part of a tile, so two routes it counts alike can then differ
    // by what their off-centre ends' lengths differ by, at those steps' pace: a few ticks on grass, more on dear
    // terrain. A step within one tile, from an off-centre point to the goal on it, is its length at
    // what a straight one takes a milli-tile on that tile's cost. A tile its kind can no longer cross, where only a
    // load onto another map can leave a step, slows it no more than the cheapest. False when a point is off the map.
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
        walk.StepStart = from;
        walk.StepEnd = nx == tx && ny == ty ? to : MessyMap.Centre(nx, ny);
        long effort;
        if (sx == 0 && sy == 0)
        {
            effort = EffortPerSpeed * CostAt(moves, x, y) * Rounded(Squared(to, from));
        }
        else
        {
            // The whole step, centre to centre, as the search counts it, twice; its pace, what a milli-tile of it
            // takes; and from or to a point off a centre, its length at that pace.
            var diagonal = sx != 0 && sy != 0;
            long whole = diagonal
                ? 2L
                    * PathGrid.Diagonal
                    * (CostAt(moves, x, y) + CostAt(moves, nx, ny) + CostAt(moves, nx, y) + CostAt(moves, x, ny))
                : 2L * PathGrid.Straight * (CostAt(moves, x, y) + CostAt(moves, nx, ny));
            var centred = from == MessyMap.Centre(x, y) && walk.StepEnd == MessyMap.Centre(nx, ny);
            effort = centred
                ? whole
                : whole * Rounded(Squared(walk.StepEnd, from)) / (diagonal ? DiagonalLength : MessyMap.TileSize);
        }
        walk.Effort = (int)Math.Max(1, effort); // at least one: the step's end isn't where it stands
        walk.Left = walk.Effort;
        return true;
    }

    // What tile (x, y), of the map, costs the kind at `moves` to cross, 1 at least.
    private int CostAt(int moves, int x, int y) => Math.Max(1, _map.Cost(moves, x, y));

    /// <summary>
    /// After a load across a data edit (<see cref="ILoadRepair"/>): each unit standing off a map made smaller, or on a
    /// tile its kind of movement can no longer cross, moved to the nearest point of the nearest tile it can, by the rule
    /// an order's point is moved by (<see cref="MessyMap.Reachable"/>), where it stands; each kind's count said once.
    /// A unit whose kind crosses no tile of the map stands where it is, and its orders are refused, as before. A unit
    /// where it may be that walks asks its way again, from the end of the step it's on when that's still open to it,
    /// else from where it stands, so no step leads it onto a tile the edit closed; it stands when no route is left.
    /// That's one search for each walker, on the load's thread: about 17 µs each on a 64×64 map (decision 420's note),
    /// so some 17 ms at 1,000 walkers and 17 s at a million.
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
    // new map, as an order's is. Part-way through a step onto a tile its kind still crosses, it walks the step out at
    // the effort it set off with, and asks from the step's end (#112), so a load keeps the tick it lands there on; a
    // step onto a tile the edit closed, or off the map, is let go, and it sets off again from `at` at the new costs.
    // It stands when no route leads to its goal from where it would ask, or its goal is off the map. So no step leads
    // onto a tile the edit closed.
    private void Reroute(Position at, ref Walk walk, int moves)
    {
        if (walk.Left == 0 || !_map.Holds(walk.Goal))
        {
            walk = Standing(at);
            return;
        }
        var midStep = MidStep(walk, moves);
        if (NextWaypoint(midStep ? walk.StepEnd : at, walk.Goal, moves) is not { } next || (!midStep && next == at))
        {
            walk = Standing(at);
            return;
        }
        walk.Next = next;
        if (!midStep)
            SetStep(at, ref walk, moves);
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
