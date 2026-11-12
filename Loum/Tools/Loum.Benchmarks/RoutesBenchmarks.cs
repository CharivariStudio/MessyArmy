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
/// quarter of what the second holds more.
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
        var count = routes.Routes.Length;
        var whole = new double[count];
        var first = new double[count];
        var walked = new double[count];
        var points = new MapPoint[64];
        var turns = new MapPoint[PathSearches.MostTurns];
        long asks = 0;
        double over = 0,
            worst = 0;
        for (var pair = 0; pair < count; pair++)
        {
            var (from, goal) = routes.Routes[pair];
            long cost = 0;
            whole[pair] = Best(() => _ = map.Route(0, from, goal, points, out cost));
            first[pair] = Best(() => _ = map.WayOn(0, from, goal, turns));
            var asked = 0;
            walked[pair] = Best(() =>
            {
                // As a walker: asked again from the last turn it was given, until it stands on its goal.
                asked = 0;
                for (var at = from; at != goal; asked++)
                    at = turns[map.WayOn(0, at, goal, turns) - 1];
            });
            asks += asked;
            _ = cheapest.Route(0, from, goal, points, out var least);
            var dearer = 100.0 * (cost - least) / least;
            over += dearer;
            worst = Math.Max(worst, dearer);
        }
        Array.Sort(whole);
        Array.Sort(first);
        Array.Sort(walked);
        output.WriteLine(
            "| search | build ms | whole route µs median | p95 | first answer µs median | p95 | walked µs median | p95 | asks a route | cost over the cheapest, mean % | max % | tables MB | a search state KB |"
        );
        output.WriteLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"| {search} | {build:F0} | {Percentile(whole, 50):F0} | {Percentile(whole, 95):F0} | {Percentile(first, 50):F0} | {Percentile(first, 95):F0} | {Percentile(walked, 50):F0} | {Percentile(walked, 95):F0} | {(double)asks / count:F1} | {over / count:F2} | {worst:F2} | {(one - state) / 1024.0:F1} | {state:F0} |"
            )
        );
        return 0;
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
