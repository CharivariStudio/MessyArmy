using System.Diagnostics;
using System.Globalization;
using BenchmarkDotNet.Attributes;
using Loum.Core;

namespace Loum.Benchmarks;

/// <summary>
/// The map the two searches are compared on (decision 433): 512 by 512, drawn from a seed as hierarchy-lab drew its
/// own (its RESULTS.md, "Maps"), so no map file is kept. Two fields of value noise, four octaves each, the first's
/// widest 256 tiles a side and the second's 128; water on the lowest 12 % of the first and rock on its highest 10 %,
/// which nothing crosses; of the rest, grass, costing 1, on the lower half of the second, dirt, 2, on the next 30 %,
/// and mud, 3, above. And 300 pairs of tiles a route joins, at least 16 tiles apart, as the lab's. The same
/// generator draws a map of another side, 2048 for the edits' report (<see cref="EditsReport"/>): the noise's cells
/// are as wide, so its regions are, on a map sixteen times the tiles.
/// </summary>
internal sealed class RouteMap
{
    public const int Side = 512;
    private const int Pairs = 300;
    private const int Apart = 16;

    private RouteMap(int side, byte[] costs, (MapPoint From, MapPoint Goal)[] pairs)
    {
        Tiles = side;
        Costs = costs;
        Routes = pairs;
    }

    /// <summary>Tiles a side: <see cref="Side"/> unless another was asked.</summary>
    public int Tiles { get; }

    /// <summary>What crossing each tile costs, row by row; 0 for a tile nothing crosses.</summary>
    public byte[] Costs { get; }

    /// <summary>The pairs, each two tiles' centres in milli-tiles.</summary>
    public (MapPoint From, MapPoint Goal)[] Routes { get; }

    /// <summary>The map of <paramref name="seed"/>: the same on every run and machine.</summary>
    public static RouteMap Of(int seed) => Of(seed, Side, routes: true);

    /// <summary>
    /// The map of <paramref name="seed"/>, <paramref name="side"/> tiles a side, with its pairs when
    /// <paramref name="routes"/>: finding them takes a JPSW grid of the map, which a report of something else spares
    /// itself.
    /// </summary>
    public static RouteMap Of(int seed, int side, bool routes)
    {
        var random = new Random(seed); // a tool's draw, outside any sim; seeded, so the same map each run
        var high = Noise(random, 256, side);
        var soil = Noise(random, 128, side);
        long water = Level(high, 120),
            rock = Level(high, 900),
            grass = Level(soil, 500),
            dirt = Level(soil, 800);
        var costs = new byte[side * side];
        for (var tile = 0; tile < costs.Length; tile++)
        {
            if (high[tile] < water || high[tile] >= rock)
                continue;
            costs[tile] = (byte)(
                soil[tile] < grass ? 1
                : soil[tile] < dirt ? 2
                : 3
            );
        }
        if (!routes)
            return new RouteMap(side, costs, []);
        using var grid = new GridMap(side, side, 1, costs);
        var pairs = new (MapPoint, MapPoint)[Pairs];
        for (var made = 0; made < pairs.Length; )
        {
            int from = random.Next(costs.Length),
                goal = random.Next(costs.Length);
            var far = Math.Max(Math.Abs((from % side) - (goal % side)), Math.Abs((from / side) - (goal / side)));
            if (
                far < Apart
                || costs[from] == 0
                || costs[goal] == 0
                || !grid.Reaches(0, Centre(from, side), Centre(goal, side))
            )
            {
                continue;
            }
            pairs[made++] = (Centre(from, side), Centre(goal, side));
        }
        return new RouteMap(side, costs, pairs);
    }

    /// <summary>
    /// A map of <see cref="Side"/> tiles a side whose tiles are each drawn alone from <paramref name="seed"/>, as
    /// Messy's throwaway generator draws its own (decision 412): grass, costing 1, on 60 in a hundred, dirt, 2, on
    /// 25, and on the other 15, water or rock, which nothing crosses. Its pieces are a few tiles wide. No pairs: its
    /// short ones are <see cref="Near"/>'s.
    /// </summary>
    public static RouteMap Scattered(int seed)
    {
        var random = new Random(seed); // a tool's draw, as above
        var costs = new byte[Side * Side];
        for (var tile = 0; tile < costs.Length; tile++)
        {
            var roll = random.Next(100);
            costs[tile] = (byte)(
                roll < 60 ? 1
                : roll < 85 ? 2
                : 0
            );
        }
        return new RouteMap(Side, costs, []);
    }

    /// <summary>
    /// <paramref name="count"/> pairs of tiles of the map a route joins, fewer than <paramref name="under"/> tiles
    /// apart each way and on two tiles, drawn from <paramref name="seed"/>: a route's start, then its goal among the
    /// tiles round it.
    /// </summary>
    public (MapPoint From, MapPoint Goal)[] Near(int seed, int count, int under)
    {
        var random = new Random(seed); // a tool's draw, as above
        using var grid = new GridMap(Tiles, Tiles, 1, Costs);
        var pairs = new (MapPoint, MapPoint)[count];
        for (var made = 0; made < pairs.Length; )
        {
            var from = random.Next(Costs.Length);
            int across = (from % Tiles) + random.Next(1 - under, under),
                down = (from / Tiles) + random.Next(1 - under, under);
            if (across < 0 || down < 0 || across >= Tiles || down >= Tiles)
                continue;
            var goal = (down * Tiles) + across;
            if (
                goal == from
                || Costs[from] == 0
                || Costs[goal] == 0
                || !grid.Reaches(0, Centre(from, Tiles), Centre(goal, Tiles))
            )
            {
                continue;
            }
            pairs[made++] = (Centre(from, Tiles), Centre(goal, Tiles));
        }
        return pairs;
    }

    /// <summary>
    /// What walking straight from <paramref name="from"/> to <paramref name="to"/> costs, two tiles' centres along
    /// a row, a column or a diagonal, step by step as <see cref="Map"/> prices them: what a walker pays between two
    /// turns.
    /// </summary>
    public long Walk(MapPoint from, MapPoint to)
    {
        int across = from.X / Map.PerTile,
            down = from.Y / Map.PerTile;
        int columns = (to.X / Map.PerTile) - across,
            rows = (to.Y / Map.PerTile) - down;
        int x = Math.Sign(columns),
            y = Math.Sign(rows);
        long cost = 0;
        for (var left = Math.Max(Math.Abs(columns), Math.Abs(rows)); left > 0; left--)
        {
            long here = Cost(across, down),
                there = Cost(across + x, down + y);
            cost +=
                x != 0 && y != 0
                    ? (here + there + Cost(across + x, down) + Cost(across, down + y)) * Map.Diagonal
                    : (here + there) * Map.Straight;
            across += x;
            down += y;
        }
        return cost;
    }

    private long Cost(int across, int down) => Costs[(down * Tiles) + across];

    /// <summary>The centre of the tile at place <paramref name="tile"/>, row by row, of a map <paramref name="side"/> tiles a side.</summary>
    public static MapPoint Centre(int tile, int side) =>
        new(((tile % side) * Map.PerTile) + (Map.PerTile / 2), ((tile / side) * Map.PerTile) + (Map.PerTile / 2));

    // Four octaves of value noise over a map `side` tiles a side, the widest `cell` tiles a side: a random height at
    // each corner of a grid, and between them each tile's from its four corners by where it lies among them. Whole
    // numbers only.
    private static long[] Noise(Random random, int cell, int side)
    {
        var field = new long[side * side];
        for (var octave = 1; octave <= 8; octave *= 2)
        {
            var size = cell / octave;
            var across = (side / size) + 2;
            var corners = new long[across * across];
            for (var i = 0; i < corners.Length; i++)
                corners[i] = random.Next(1024);
            for (var tile = 0; tile < field.Length; tile++)
            {
                int left = tile % side / size,
                    above = tile / side / size;
                long along = tile % side % size,
                    below = tile / side % size;
                var upper =
                    (corners[(above * across) + left] * (size - along))
                    + (corners[(above * across) + left + 1] * along);
                var lower =
                    (corners[((above + 1) * across) + left] * (size - along))
                    + (corners[((above + 1) * across) + left + 1] * along);
                field[tile] += ((upper * (size - below)) + (lower * below)) / size; // a wide octave counts for more
            }
        }
        return field;
    }

    // The value below which `share` in a thousand of `values` lie.
    private static long Level(long[] values, int share)
    {
        var sorted = (long[])values.Clone();
        Array.Sort(sorted);
        return sorted[Math.Min(sorted.Length - 1, (int)((long)sorted.Length * share / 1000))];
    }
}

/// <summary>
/// The Mosaic against JPSW behind the one <see cref="Map"/> (decision 433), on <see cref="RouteMap"/>: a walker's
/// way on, the first answer of a route, and the whole route, every leg. One operation is one pair of the 300. For
/// the spread over the pairs, each route's own time, what the Mosaic's routes cost over JPSW's, the cheapest, and
/// each search state's memory, run <c>-- routes mosaic</c> and <c>-- routes jpsw</c> (<see cref="RoutesReport"/>).
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001",
    Justification = "BenchmarkDotNet disposes it in the cleanup it calls."
)]
public class RoutesBenchmarks
{
    private const int Count = 300;
    private RouteMap _routes = null!; // set by [GlobalSetup] before any benchmark runs
    private Map _map = null!; // as above
    private readonly MapPoint[] _turns = new MapPoint[PathSearches.MostTurns];
    private readonly MapPoint[] _points = new MapPoint[64];

    /// <summary>Which search answers.</summary>
    [Params(Search.Mosaic, Search.Jpsw)]
    public Search Search { get; set; }

    /// <summary>Draws the map and builds the search's tables on it.</summary>
    [GlobalSetup]
    public void Setup()
    {
        _routes = RouteMap.Of(20261112);
        _map = RoutesReport.Made(Search, _routes, searches: 1);
    }

    /// <summary>Frees the map.</summary>
    [GlobalCleanup]
    public void Cleanup() => _map.Dispose();

    /// <summary>A walker's first ask of each pair: its next turns, 8 at most.</summary>
    [Benchmark(OperationsPerInvoke = Count)]
    public int WayOn()
    {
        var turns = 0;
        foreach (var (from, goal) in _routes.Routes)
            turns += _map.WayOn(0, from, goal, _turns);
        return turns;
    }

    /// <summary>Each pair's whole route, every leg found, its first 64 turns written.</summary>
    [Benchmark(OperationsPerInvoke = Count)]
    public int Route()
    {
        var turns = 0;
        foreach (var (from, goal) in _routes.Routes)
            turns += _map.Route(0, from, goal, _points, out _);
        return turns;
    }
}

/// <summary>
/// The comparison decision 433 keeps JPSW for, as a table's row: <c>dotnet run -c Release --project
/// Loum/Tools/Loum.Benchmarks -- routes mosaic</c>, then <c>-- routes jpsw</c>, each in its own process so its
/// memory is its own, under <c>systemd-run --user --scope -q -p MemoryMax=...</c>. For the search on
/// <see cref="RouteMap"/>: what building its tables takes; each of the 300 routes' own time, the best of 5 runs,
/// at the median and the 95th percentile, for the whole route, for a walker's first answer, and for a walker
/// asking its way on from turn to turn until it arrives, with how many asks that is; what the routes cost over the
/// cheapest, JPSW's; and what the tables and each search's state hold in memory, read from the kernel's count of
/// the process's resident memory (Linux): a map made for one search, and one made for five, a state being a
/// quarter of what the second holds more. Then decision 436's short routes, 300 pairs under 64 tiles apart on that
/// map and 300 on one drawn tile by tile (<see cref="RouteMap.Scattered"/>): the whole route's and the walk's times,
/// and what each costs over the cheapest, the walk priced stretch by stretch as the walker goes.
/// </summary>
internal static class RoutesReport
{
    private const int Runs = 5;

    /// <summary>A map of <paramref name="routes"/> under <paramref name="search"/>, made for <paramref name="searches"/> of them at once.</summary>
    public static Map Made(Search search, RouteMap routes, int searches) =>
        search == Search.Mosaic
            ? new Mosaic(routes.Tiles, routes.Tiles, 1, routes.Costs, searches)
            : new GridMap(routes.Tiles, routes.Tiles, 1, routes.Costs, searches);

    public static int Run(Search search, TextWriter output)
    {
        var routes = RouteMap.Of(20261112);
        var before = Resident();
        var clock = Stopwatch.StartNew();
        using var map = Made(search, routes, searches: 1);
        var build = clock.Elapsed.TotalMilliseconds;
        var one = Resident() - before;
        double state;
        using (Made(search, routes, searches: 5))
            state = (Resident() - before - one - one) / 4.0; // a second map's tables and five states, less one's
        // The cheapest there is, JPSW's: asked after the memory is read, so it's none of it.
        using var cheapest = Made(Search.Jpsw, routes, searches: 1);
        var all = Measured.Of(map, cheapest, routes, routes.Routes);
        output.WriteLine(
            "| search | build ms | whole route µs median | p95 | first answer µs median | p95 | walked µs median | p95 | asks a route | cost over the cheapest, mean % | max % | tables MB | a search state KB |"
        );
        output.WriteLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"| {search} | {build:F0} | {all.Whole(50):F0} | {all.Whole(95):F0} | {all.First(50):F0} | {all.First(95):F0} | {all.Walked(50):F0} | {all.Walked(95):F0} | {all.Asks:F1} | {all.Over:F2} | {all.Worst:F2} | {(one - state) / 1024.0:F1} | {state:F0} |"
            )
        );
        // Decision 436's short routes: 300 pairs under 64 tiles apart, on this map and on one drawn tile by tile.
        output.WriteLine();
        output.WriteLine(
            "| short routes | search | whole route µs median | p95 | walked µs median | p95 | asks a route | whole route over the cheapest, mean % | max % | walked, mean % | max % |"
        );
        output.WriteLine("| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
        Short(output, search, "lab's", routes, map, cheapest);
        var scattered = RouteMap.Scattered(20261113);
        using var scatteredMap = Made(search, scattered, searches: 1);
        using var scatteredCheapest = Made(Search.Jpsw, scattered, searches: 1);
        Short(output, search, "tile by tile", scattered, scatteredMap, scatteredCheapest);
        return 0;
    }

    // A row of the short routes' table: `routes`' near pairs on `map`, against `cheapest`.
    private static void Short(TextWriter output, Search search, string name, RouteMap routes, Map map, Map cheapest)
    {
        var near = Measured.Of(map, cheapest, routes, routes.Near(20261114, 300, 64));
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"| {name} | {search} | {near.Whole(50):F1} | {near.Whole(95):F1} | {near.Walked(50):F1} | {near.Walked(95):F1} | {near.Asks:F1} | {near.Over:F2} | {near.Worst:F2} | {near.WalkedOver:F2} | {near.WalkedWorst:F2} |"
            )
        );
    }

    // What a set of pairs measured on a map: each pair's own times, sorted, and the costs over the cheapest.
    private sealed class Measured
    {
        private double[] _whole = [];
        private double[] _first = [];
        private double[] _walked = [];

        public double Asks { get; private set; }
        public double Over { get; private set; }
        public double Worst { get; private set; }
        public double WalkedOver { get; private set; }
        public double WalkedWorst { get; private set; }

        public double Whole(int percent) => Percentile(_whole, percent);

        public double First(int percent) => Percentile(_first, percent);

        public double Walked(int percent) => Percentile(_walked, percent);

        // Each pair's whole route, first answer and walk timed, the best of `Runs`; then what the whole route and
        // the walk cost over the cheapest, JPSW's.
        public static Measured Of(Map map, Map cheapest, RouteMap routes, (MapPoint From, MapPoint Goal)[] pairs)
        {
            var count = pairs.Length;
            var measured = new Measured
            {
                _whole = new double[count],
                _first = new double[count],
                _walked = new double[count],
            };
            var points = new MapPoint[64];
            var turns = new MapPoint[PathSearches.MostTurns];
            long asks = 0;
            double over = 0,
                worst = 0,
                walkedOver = 0,
                walkedWorst = 0;
            for (var pair = 0; pair < count; pair++)
            {
                var (from, goal) = pairs[pair];
                long cost = 0;
                measured._whole[pair] = Best(() => _ = map.Route(0, from, goal, points, out cost));
                measured._first[pair] = Best(() => _ = map.WayOn(0, from, goal, turns));
                var asked = 0;
                measured._walked[pair] = Best(() =>
                {
                    // As a walker: asked again from the last turn it was given, until it stands on its goal.
                    asked = 0;
                    for (var at = from; at != goal; asked++)
                        at = turns[map.WayOn(0, at, goal, turns) - 1];
                });
                asks += asked;
                // The walk again, untimed, each straight stretch priced.
                long walked = 0;
                for (var at = from; at != goal; )
                {
                    var given = map.WayOn(0, at, goal, turns);
                    for (var i = 0; i < given; i++)
                    {
                        walked += routes.Walk(at, turns[i]);
                        at = turns[i];
                    }
                }
                _ = cheapest.Route(0, from, goal, points, out var least);
                var dearer = 100.0 * (cost - least) / least;
                over += dearer;
                worst = Math.Max(worst, dearer);
                var walkedDearer = 100.0 * (walked - least) / least;
                walkedOver += walkedDearer;
                walkedWorst = Math.Max(walkedWorst, walkedDearer);
            }
            Array.Sort(measured._whole);
            Array.Sort(measured._first);
            Array.Sort(measured._walked);
            measured.Asks = (double)asks / count;
            measured.Over = over / count;
            measured.Worst = worst;
            measured.WalkedOver = walkedOver / count;
            measured.WalkedWorst = walkedWorst;
            return measured;
        }
    }

    // The least of `Runs` runs of `route`, in microseconds: one route's own time, the machine's noise left out.
    private static double Best(Action route)
    {
        var best = double.MaxValue;
        for (var run = 0; run < Runs; run++)
        {
            var started = Stopwatch.GetTimestamp();
            route();
            best = Math.Min(best, Stopwatch.GetElapsedTime(started).TotalMicroseconds);
        }
        return best;
    }

    private static double Percentile(double[] sorted, int percent) =>
        sorted[Math.Min(sorted.Length - 1, sorted.Length * percent / 100)];

    // The process's resident memory now, in KB, as the kernel counts it.
    private static long Resident()
    {
        foreach (var line in File.ReadLines("/proc/self/status"))
        {
            if (line.StartsWith("VmRSS:", StringComparison.Ordinal))
                return long.Parse(line.AsSpan(6).Trim().ToString().Split(' ')[0], CultureInfo.InvariantCulture);
        }
        return 0;
    }
}
