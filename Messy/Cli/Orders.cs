using System.Globalization;
using Loum.Core;
using Messy.Game;
using Messy.Game.Systems;

namespace Messy.Cli;

/// <summary>
/// <c>run --orders</c> (decision 491; #135, m5e): many move orders in one run, the same pairs under either search. All
/// of them are drawn before the first tick from a stream of the run's seed, the map's tiles and where the start's
/// mobile units stand. Each goal is the centre of a tile every kind of movement crosses whole and no footprint masks,
/// in the same four-connected stretch of such tiles as the order's start, so either search reaches it, at least
/// <see cref="LeastApart"/> tiles away either way (the library bench's rule). The units take them in turn, by
/// <see cref="SimId"/>, each order's start the goal of the unit's order before it, so the pairs don't hang on the
/// search. A unit takes its next order the tick after it arrives. An order rejected, or a walk that lets its goal go,
/// ends that unit's orders, so every pair walked is the one drawn. A watcher, read only, as the census is (decision 406).
/// </summary>
internal sealed class Orders : IWatcher
{
    /// <summary>The fewest tiles apart, either way, an order's goal is from its start: the library bench's rule.</summary>
    internal const int LeastApart = 16;

    /// <summary>
    /// The CSV's header, a row an order after it (decision 491's <c>--orders-out</c>, for the optimum tool): with each
    /// order's kind of movement, by its place in the data, and the radius in milli-tiles its unit walked with, 0 for a
    /// point (decision 495).
    /// </summary>
    internal const string Header =
        "order,unit,kind,movement,radius,from_x,from_y,goal_x,goal_y,ran,arrived,ticks,walked,walked_exact,route_cost,box,outcome";

    // Draws of a tile for one goal before the unit's orders end, its stretch of the map having too few far enough.
    private const int MostTries = 1 << 16;

    private readonly WalkersQuery _walkers;
    private readonly WatchReader<CommandRejected> _rejected;
    private readonly MessyMap _map;
    private readonly TextWriter _output;
    private readonly TextWriter? _csv;
    private readonly SimId[] _units; // by SimId
    private readonly Dictionary<SimId, int> _slots = []; // each unit's place in `_units`; looked up only (D2)
    private readonly int[] _kinds; // each unit's route kind
    private readonly Position[] _at; // where each unit stood at the last tick watched
    private readonly List<Order>[] _plans; // each unit's orders, in the order it takes them
    private readonly int[] _taken; // how many of its plan each unit was sent
    private readonly Order?[] _walking; // each unit's order in flight
    private readonly bool[] _ended; // a unit whose orders ended early
    private readonly List<Order> _all = []; // every order planned, by its number
    private readonly long _last;

    public Orders(WatchSetup setup, MessyMap map, int count, ulong seed, long last, TextWriter output, TextWriter? csv)
    {
        _walkers = WalkersQuery.Build(setup.View);
        _rejected = setup.Events<CommandRejected>();
        _map = map;
        _output = output;
        _csv = csv;
        _last = last;
        var found = new List<(SimId Unit, Position At, int Kind)>();
        foreach (var chunk in _walkers.Chunks)
        {
            var ids = chunk.SimId;
            var positions = chunk.Position;
            var mobiles = chunk.Mobile;
            for (var i = 0; i < ids.Length; i++)
                found.Add((ids[i], positions[i], mobiles[i].Kind));
        }
        found.Sort(static (a, b) => a.Unit.CompareTo(b.Unit)); // D5: a SimId is unique
        _units = [.. found.AsValueEnumerable().Select(static u => u.Unit)];
        _kinds = [.. found.AsValueEnumerable().Select(static u => u.Kind)];
        _at = [.. found.AsValueEnumerable().Select(static u => u.At)];
        for (var slot = 0; slot < _units.Length; slot++)
            _slots[_units[slot]] = slot;
        _plans = new List<Order>[_units.Length];
        for (var slot = 0; slot < _plans.Length; slot++)
            _plans[slot] = [];
        _taken = new int[_units.Length];
        _walking = new Order?[_units.Length];
        _ended = new bool[_units.Length];
        Plan(count, seed);
        Csv(Header);
    }

    /// <summary>How many orders were drawn: the count asked, less those a unit's stretch of the map had no goal for.</summary>
    public int Planned => _all.Count;

    /// <summary>True when every order drawn was walked, rejected or let go: nothing more to send or watch.</summary>
    public bool Done
    {
        get
        {
            for (var slot = 0; slot < _units.Length; slot++)
            {
                if (_walking[slot] is not null || (!_ended[slot] && _taken[slot] < _plans[slot].Count))
                    return false;
            }
            return true;
        }
    }

    // Every order, drawn as the summary says, from a SplitMix64 stream of `seed` (a tool's, outside the sim: D3 is the
    // sim's rule), so the same seed, map and start give the same pairs whatever the search.
    private void Plan(int count, ulong seed)
    {
        var size = _map.Size;
        var tiles = size * size;
        var stretch = Stretches(out var open);
        var random = new SplitMix(seed ^ 0x6f72646572735f31UL); // "orders_1"
        var from = (Position[])_at.Clone();
        var stopped = new bool[_units.Length];
        for (var i = 0; i < count && _units.Length > 0; i++)
        {
            var slot = i % _units.Length;
            if (stopped[slot])
                continue;
            if (!_map.Holds(from[slot]))
            {
                stopped[slot] = true; // a unit off the map, unplaced or a smaller map's, takes none
                continue;
            }
            var start = _map.TileOf(from[slot]);
            var goal = -1;
            for (var tries = 0; tries < MostTries && open[start] && goal < 0; tries++)
            {
                var tile = (int)(random.Next() % (ulong)tiles);
                var far =
                    Math.Max(Math.Abs((tile % size) - (start % size)), Math.Abs((tile / size) - (start / size)))
                    >= LeastApart;
                if (open[tile] && stretch[tile] == stretch[start] && far)
                    goal = tile;
            }
            if (goal < 0)
            {
                stopped[slot] = true; // its stretch has no goal far enough, or its start is on no open tile
                continue;
            }
            var order = new Order(
                _all.Count,
                _units[slot],
                _kinds[slot],
                from[slot],
                MessyMap.Centre(goal % size, goal / size)
            );
            _all.Add(order);
            _plans[slot].Add(order);
            from[slot] = order.Goal;
        }
    }

    // Each tile's stretch: the four-connected tiles every route kind crosses whole and no footprint masks, numbered from
    // 0 in tile order; -1 for every other tile. `open` says which tiles those are.
    private int[] Stretches(out bool[] crossedWhole)
    {
        var size = _map.Size;
        var open = crossedWhole = new bool[size * size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var crossed = !_map.Cut(x, y);
                for (var kind = 0; kind < _map.Terrains.Kinds && crossed; kind++)
                    crossed = _map.Cost(kind, x, y) != 0;
                open[(y * size) + x] = crossed;
            }
        }
        var stretch = new int[open.Length];
        Array.Fill(stretch, -1);
        var queue = new Queue<int>();
        var next = 0;
        for (var tile = 0; tile < open.Length; tile++)
        {
            if (!open[tile] || stretch[tile] >= 0)
                continue;
            stretch[tile] = next;
            queue.Enqueue(tile);
            while (queue.TryDequeue(out var at))
            {
                int x = at % size,
                    y = at / size;
                Spread(x - 1, y);
                Spread(x + 1, y);
                Spread(x, y - 1);
                Spread(x, y + 1);
            }
            next++;
        }
        return stretch;

        void Spread(int x, int y)
        {
            if (x < 0 || y < 0 || x >= size || y >= size)
                return;
            var tile = (y * size) + x;
            if (open[tile] && stretch[tile] < 0)
            {
                stretch[tile] = next;
                queue.Enqueue(tile);
            }
        }
    }

    /// <summary>
    /// The orders to send before the next tick: each unit with none in flight and its next one drawn takes it. Its
    /// route, as <see cref="Map.Route(int, MapPoint, MapPoint, Span{MapPoint}, out long)"/> gives it whole from where
    /// the unit stands, and whether the box found it (decision 447), are asked now, between two ticks.
    /// </summary>
    public IReadOnlyList<Order> Due()
    {
        var due = new List<Order>();
        for (var slot = 0; slot < _units.Length; slot++)
        {
            if (_walking[slot] is not null || _ended[slot] || _taken[slot] >= _plans[slot].Count)
                continue;
            var order = _plans[slot][_taken[slot]];
            if (!_map.Holds(_at[slot]))
            {
                _ended[slot] = true; // off the map: nothing to ask from
                continue;
            }
            order.From = _at[slot];
            Priced(order);
            due.Add(order);
        }
        return due;
    }

    /// <summary>Says <paramref name="order"/> was sent as <paramref name="stamp"/>, to run on tick <paramref name="ran"/>.</summary>
    public void Sent(Order order, in CommandStamp stamp, long ran)
    {
        var slot = _slots[order.Unit];
        order.Sequence = stamp.Sequence;
        order.Ran = ran;
        order.Prev = _at[slot];
        order.Before = MovementSystem.Standing(_at[slot]);
        _walking[slot] = order;
        _taken[slot]++;
    }

    // The whole route the map's search gives the order now, its cost in the search's own units, and the box's say.
    private void Priced(Order order)
    {
        if (_map.Routes is not { } routes)
            return;
        Span<MapPoint> none = [];
        _ = routes.Route(order.Kind, Point(order.From), Point(order.Goal), none, out var cost);
        order.RouteCost = cost;
        if (routes.Search == Search.Mosaic)
            order.Box = routes.Box(order.Kind, Point(order.From), Point(order.Goal)) is not null;
    }

    private static MapPoint Point(Position at) => new(at.X, at.Y);

    // A point in tiles, three decimals, as the walk's lines write one: `31.500,30.500`.
    private static string Tiles(Position point) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{point.X / (decimal)MessyMap.TileSize:0.000},{point.Y / (decimal)MessyMap.TileSize:0.000}"
        );

    public void Watch(in Tick tick)
    {
        foreach (var rejected in _rejected.Read())
        {
            for (var slot = 0; slot < _walking.Length; slot++)
            {
                if (_walking[slot] is { } order && order.Sequence == rejected.Sequence)
                    End(slot, tick.Number, $"rejected: {(MoveRefusal)rejected.Reason}");
            }
        }
        foreach (var chunk in _walkers.Chunks)
        {
            var ids = chunk.SimId;
            var positions = chunk.Position;
            var walks = chunk.Walk;
            for (var i = 0; i < ids.Length; i++)
            {
                if (!_slots.TryGetValue(ids[i], out var slot))
                    continue; // spawned in play: no order of its
                var (at, walk) = (positions[i], walks[i]);
                _at[slot] = at;
                if (_walking[slot] is not { } order || tick.Number < order.Ran)
                    continue;
                order.WalkGoal ??= walk.Goal; // the order ran this tick: the goal the walk took, the nearest it crosses
                Walked(order, at, walk);
                if (at == order.WalkGoal && walk.Left == 0)
                {
                    order.Arrived = tick.Number;
                    Finish(slot, "arrived");
                }
                else if (walk.Goal != order.WalkGoal)
                {
                    End(slot, tick.Number, $"stopped at {Tiles(at)}: no route on");
                }
            }
        }
    }

    // The effort walked since the last tick, in the walk's own units: the straight stretches from where the unit stood,
    // through each point it was to walk through that it passed (last tick's waypoint, then its cut's or wrap's points,
    // decisions 468 to 471: those before the waypoint it walks to now, all of them when that's a new answer's), to
    // where it stands. A stretch the walk's line test refuses, which skips a new answer's points passed within the
    // tick, is left out and the order's effort said inexact.
    private void Walked(Order order, Position at, in Walk now)
    {
        var before = order.Before;
        Span<Position> chain = [before.Next, before.Cut1, before.Cut2, before.Cut3];
        chain = chain[..(1 + Math.Clamp((int)before.CutsLeft, 0, 3))];
        var passed = chain.IndexOf(now.Next);
        if (passed < 0)
            passed = chain.Length;
        var from = order.Prev;
        foreach (var point in chain[..passed])
        {
            Stretch(order, from, point);
            from = point;
        }
        Stretch(order, from, at);
        order.Prev = at;
        order.Before = now;
    }

    private void Stretch(Order order, Position from, Position to)
    {
        if (from == to)
            return;
        if (MovementSystem.Straight(_map, order.Kind, from, to, out var effort))
            order.Walked += effort;
        else
            order.Exact = false;
    }

    /// <summary>Why the CSV couldn't be written, a full disk or a drive gone; null while it could. Nothing more is written to it then.</summary>
    public string? CsvFailure { get; private set; }

    private void Csv(string row)
    {
        if (_csv is null || CsvFailure is not null)
            return;
        try
        {
            _csv.WriteLine(row);
        }
        catch (IOException error)
        {
            CsvFailure = error.Message;
        }
    }

    // The order in flight in `slot` ended at `tick` for `why`, and with it the unit's orders.
    private void End(int slot, long tick, string why)
    {
        _ended[slot] = true;
        _walking[slot]!.Arrived = tick; // !: called for an order in flight
        Finish(slot, why);
    }

    private void Finish(int slot, string outcome)
    {
        var order = _walking[slot]!; // !: called for an order in flight
        order.Outcome = outcome;
        _walking[slot] = null;
        _output.WriteLine(Line(order));
        Csv(Row(order));
    }

    /// <summary>
    /// Says what became of the orders: each still in flight or never sent by the run's last tick, a line and a row
    /// each, then how many arrived, were rejected or let go, and were never walked.
    /// </summary>
    public void Summary(long tick)
    {
        for (var slot = 0; slot < _units.Length; slot++)
        {
            if (_walking[slot] is { } order)
            {
                order.Outcome = $"still walking at tick {tick}";
                _output.WriteLine(Line(order));
                Csv(Row(order));
            }
            for (var i = _taken[slot]; i < _plans[slot].Count; i++)
            {
                var unsent = _plans[slot][i];
                unsent.Outcome = _ended[slot] ? "not sent: the unit's orders ended" : $"not sent by tick {_last}";
                Csv(Row(unsent));
            }
        }
        var arrived = _all.AsValueEnumerable().Count(static o => o.Outcome == "arrived");
        var sent = _all.AsValueEnumerable().Count(static o => o.Ran > 0);
        _output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Orders: {_all.Count} drawn, {sent} sent, {arrived} arrived, {sent - arrived} rejected, let go or still walking, {_all.Count - sent} not sent."
            )
        );
    }

    private static string Line(Order o) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"  order {o.Number}  unit {o.Unit.Value}  {Tiles(o.From)} → {Tiles(o.Goal)}  {o.Outcome}{(o.Outcome == "arrived" ? $" after {o.Arrived - o.Ran + 1} ticks" : "")}, walked {o.Walked / 2}{(o.Exact ? "" : "~")}, route {o.RouteCost}{(o.Box is true ? ", the box's" : "")}"
        );

    private string Row(Order o) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{o.Number},{o.Unit.Value},{o.Kind},{_map.Terrains.Movement(o.Kind)},{_map.Terrains.Radius(o.Kind)},{o.From.X},{o.From.Y},{o.Goal.X},{o.Goal.Y},{o.Ran},{o.Arrived},{(o.Outcome == "arrived" ? o.Arrived - o.Ran + 1 : 0)},{o.Walked / 2},{(o.Exact ? 1 : 0)},{o.RouteCost},{(o.Box is { } box ? (box ? "1" : "0") : "")},\"{o.Outcome}\""
        );

    /// <summary>An order drawn, and what became of it.</summary>
    internal sealed class Order(int number, SimId unit, int kind, Position from, Position goal)
    {
        /// <summary>Its place among the orders drawn, from 0.</summary>
        public int Number { get; } = number;

        /// <summary>The unit that takes it.</summary>
        public SimId Unit { get; } = unit;

        /// <summary>That unit's route kind (decision 474).</summary>
        public int Kind { get; } = kind;

        /// <summary>Where the unit stood when it was sent: the goal of its order before it, or its start.</summary>
        public Position From { get; set; } = from;

        /// <summary>Where it sends the unit: a tile's centre, in milli-tiles.</summary>
        public Position Goal { get; } = goal;

        /// <summary>The sequence it was sent as, which a rejection names.</summary>
        public long Sequence { get; set; }

        /// <summary>The tick it ran on, 0 for one never sent.</summary>
        public long Ran { get; set; }

        /// <summary>The tick it arrived on, or ended on.</summary>
        public long Arrived { get; set; }

        /// <summary>The goal the walk took for it, the nearest point the unit crosses; null before it ran.</summary>
        public Position? WalkGoal { get; set; }

        /// <summary>Where the unit stood at the last tick watched, while it walks this order.</summary>
        public Position Prev { get; set; }

        /// <summary>The unit's walk at the last tick watched: the points it was to walk through from there.</summary>
        public Walk Before { get; set; }

        /// <summary>The effort walked, in the walk's units (twice the search's, decision 420's scale).</summary>
        public long Walked { get; set; }

        /// <summary>False when a stretch of its walk couldn't be priced, its effort then a little short.</summary>
        public bool Exact { get; set; } = true;

        /// <summary>
        /// <see cref="Map.Route(int, MapPoint, MapPoint, Span{MapPoint}, out long)"/>'s whole cost from where it was
        /// sent; -1 when not asked.
        /// </summary>
        public long RouteCost { get; set; } = -1;

        /// <summary>Whether the box found its route (decision 447); null under JPSW, which has none.</summary>
        public bool? Box { get; set; }

        /// <summary>What became of it: <c>arrived</c>, its rejection, its stop, or why it wasn't walked.</summary>
        public string Outcome { get; set; } = "";
    }

    // SplitMix64: a tool's stream, the same on every machine.
    private sealed class SplitMix(ulong seed)
    {
        private ulong _state = seed;

        public ulong Next()
        {
            var z = _state += 0x9e3779b97f4a7c15UL;
            z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9UL;
            z = (z ^ (z >> 27)) * 0x94d049bb133111ebUL;
            return z ^ (z >> 31);
        }
    }
}
