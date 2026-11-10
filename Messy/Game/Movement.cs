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
/// Where a unit walks (decision 416): its goal, and its next waypoint, which is the goal itself until the search comes
/// (m3). A unit standing still has both where it stands. One plain value with no route to go stale: 20 bytes, the
/// 16 decision 416 counts and what's left of the way to the next waypoint, so the walk keeps its speed exactly.
/// </summary>
[State]
public struct Walk
{
    /// <summary>Where it's sent, in milli-tiles.</summary>
    public Position Goal;

    /// <summary>Where it walks straight to now, in milli-tiles: the goal, in m1.</summary>
    public Position Next;

    /// <summary>
    /// Milli-tiles left to <see cref="Next"/>: its straight distance, rounded, when the unit set off for it, less its
    /// speed each tick since. The walk counts down this, not the distance it measures again each tick, whose rounding
    /// would add up, so a unit lands on its waypoint at the tick its speed says.
    /// </summary>
    public int Left;
}

/// <summary>A unit's speed (<c>mobile.speed</c>), in milli-tiles per tick: from the data, never changed.</summary>
[Fixed]
public struct Mobile
{
    /// <summary>Milli-tiles per tick, more than 0.</summary>
    public int Speed;
}

/// <summary>
/// Messy's first command (decision 374): the player sends <paramref name="Unit"/> to <paramref name="To"/>, the point
/// clicked, in milli-tiles, converted once on the clicking machine. Sent with <c>sim.Send(player, new MoveUnit(...))</c>,
/// it runs first in the next tick: a point on a blocked tile goes to the nearest walkable one; a unit that isn't a
/// living <c>mobile</c> one, or a point off the map, is a <see cref="CommandRejected"/> with a <see cref="MoveRefusal"/>.
/// </summary>
/// <param name="Unit">The unit, by its stable id.</param>
/// <param name="To">The point, in milli-tiles.</param>
public readonly record struct MoveUnit(SimId Unit, Position To);

/// <summary>Why a <see cref="MoveUnit"/> was rejected: a <see cref="CommandRejected.Reason"/>, as an int.</summary>
public enum MoveRefusal
{
    /// <summary>The point is off the map.</summary>
    OffMap = 1,

    /// <summary>No tile of the map is walkable.</summary>
    NoWalkableTile = 2,

    /// <summary>No living unit has that id.</summary>
    NoSuchUnit = 3,

    /// <summary>The unit isn't <c>mobile</c>.</summary>
    NotMobile = 4,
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
    /// with the start's units placed on it; then the walk, which runs <see cref="MoveUnit"/>. Returns the map, which a
    /// presenter builds its tile map from.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The data has no map, or the map has fewer walkable tiles than mobile units.</exception>
    public static MessyMap Add(Sim sim, GameData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var size = data.Settings<MapSettings>().Size;
        if (size < 1)
            throw new InvalidOperationException("The data has no map: write `map: { size: 64 }`.");
        return Add(sim, setup => MessyMap.Generate((int)size, setup.Random));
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
                walks[row] = new Walk { Goal = start, Next = start };
            }
        }
    }

    /// <inheritdoc/>
    public void Run(in Tick tick) { }
}

/// <summary>
/// The walk (decisions 374, 411 and 416), and <see cref="MoveUnit"/>'s handler. An order is checked when it runs, first
/// in the tick: a point off the map is rejected, a point on a blocked tile goes to the nearest walkable one. The walk's
/// pass then gives each order to its unit, a later order replacing an earlier one, and rejects those whose unit isn't a
/// living mobile one. Then every unit away from its next waypoint moves its speed along the straight line to it, in
/// integers, and lands exactly on it. Units walk through walls until the search comes (m3); nothing weighs an order
/// against a unit's own goals (decision 413).
/// </summary>
internal sealed class Walking : ISystem, ICommandHandler<MoveUnit>
{
    private readonly MessyMap _map;
    private readonly WalkerQuery _walkers;
    private readonly StillQuery _still;
    private readonly CommandRejections _rejections;

    [NotSimState("scratch: this tick's orders, empty between ticks")]
    private (SimId Unit, Position To, CommandStamp Stamp, bool Given)[] _orders = new (
        SimId,
        Position,
        CommandStamp,
        bool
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
        setup.Handle(this);
    }

    /// <inheritdoc/>
    public void Handle(in Tick tick, in Command<MoveUnit> command)
    {
        var to = command.Value.To;
        if (!_map.Holds(to))
        {
            _rejections.Reject(command.Stamp, (int)MoveRefusal.OffMap);
            return;
        }
        if (_map.Reachable(to) is not { } reachable)
        {
            _rejections.Reject(command.Stamp, (int)MoveRefusal.NoWalkableTile);
            return;
        }
        if (_count == _orders.Length)
        {
            Array.Resize(ref _orders, _orders.Length * 2);
            Array.Resize(ref _byUnit, _byUnit.Length * 2);
        }
        _orders[_count] = (command.Value.Unit, reachable, command.Stamp, false);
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
                    Give(byUnit, units[row], positions[row], ref walks[row]);
                Step(ref positions[row], ref walks[row], mobiles[row].Speed);
            }
        }
        if (_count == 0)
            return;
        RejectUngiven();
        _count = 0;
    }

    // The tick's last order for `unit`, if any, given to it: its goal and its next waypoint, the goal until m3.
    private void Give(ReadOnlySpan<(long Unit, int Order)> byUnit, SimId unit, Position position, ref Walk walk)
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
        var to = _orders[byUnit[last].Order].To;
        walk = new Walk
        {
            Goal = to,
            Next = to,
            Left = (int)Rounded(Squared(to, position)), // at most the map's diagonal: an int
        };
        for (var i = last; i >= 0 && byUnit[i].Unit == unit.Value; i--)
            _orders[byUnit[i].Order].Given = true; // a unit's earlier orders are replaced, not rejected
    }

    // A tick of the walk: `speed` milli-tiles along the straight line to the next waypoint, landing exactly on it at
    // the tick its distance says: what's left counts down by the speed, and the unit stands that far from the
    // waypoint, along the line from where it is, rounded to the nearest milli-tile, so no rounding adds up.
    private static void Step(ref Position position, ref Walk walk, int speed)
    {
        var next = walk.Next;
        if (position == next)
            return;
        if (walk.Left <= speed)
        {
            position = next; // m3: here a unit asks for its next waypoint, until it's the goal
            walk.Left = 0;
            return;
        }
        walk.Left -= speed;
        long dx = next.X - position.X,
            dy = next.Y - position.Y;
        var length = SquareRoot((dx * dx) + (dy * dy)); // at least 1: the unit isn't on the waypoint
        position = new Position(
            next.X - (int)Nearest(dx * walk.Left, length),
            next.Y - (int)Nearest(dy * walk.Left, length)
        );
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

    // `value / by`, rounded to the nearest, halves away from zero; `by` is more than 0.
    private static long Nearest(long value, long by) =>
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

    // The tick's orders no unit took, in the order they ran: a unit that isn't mobile, or none with the id.
    private void RejectUngiven()
    {
        var anyLeft = false;
        for (var i = 0; i < _count; i++)
            anyLeft |= !_orders[i].Given;
        if (!anyLeft)
            return;
        // Which are a still unit's, found in any row order; then each rejected in the order it ran. They come after the
        // tick's rejections of a point, published as each order ran, before any system.
        for (var i = 0; i < _count; i++)
        {
            if (_orders[i].Given)
                continue;
            var refusal = IsStill(_orders[i].Unit) ? MoveRefusal.NotMobile : MoveRefusal.NoSuchUnit;
            _rejections.Reject(_orders[i].Stamp, (int)refusal);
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
