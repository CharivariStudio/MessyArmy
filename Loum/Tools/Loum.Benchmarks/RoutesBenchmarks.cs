using System.Diagnostics;
using System.Globalization;
using BenchmarkDotNet.Attributes;
using Loum.Core;
using Loum.Values;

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

    private RouteMap(int side, byte[] costs, (MapPoint From, MapPoint Goal)[] pairs, Woods? woods = null)
    {
        Tiles = side;
        Costs = costs;
        Routes = pairs;
        Standing = woods;
    }

    /// <summary>
    /// What stands on a wooded map (m5b, <see cref="Wooded"/>): its ground, each tile's mask and the placed objects;
    /// null on a bare one.
    /// </summary>
    public Woods? Standing { get; }

    /// <summary>What stands on a wooded map.</summary>
    internal sealed record Woods(MapGround Ground, ulong[] Masks, MapObject[] Objects);

    // Messy's tree and boulder as its editor tool wrote them (Messy/Data/Generated/footprints.yaml, decision 441):
    // copied here so the benchmark runs without Messy's data (decision 452). A trunk 0.42 tiles across, a boulder 0.5.
    private static readonly Shapes Tree = new([
        [
            [
                (112, -75),
                (144, -35),
                (171, 6),
                (191, 46),
                (204, 85),
                (210, 121),
                (207, 152),
                (196, 177),
                (177, 196),
                (152, 207),
                (121, 210),
                (85, 204),
                (46, 191),
                (6, 171),
                (-35, 144),
                (-75, 112),
                (-112, 75),
                (-144, 35),
                (-171, -6),
                (-191, -46),
                (-204, -85),
                (-210, -121),
                (-207, -152),
                (-196, -177),
                (-177, -196),
                (-152, -207),
                (-121, -210),
                (-85, -204),
                (-46, -191),
                (-6, -171),
                (35, -144),
                (75, -112),
            ],
        ],
    ]);

    private static readonly Shapes Boulder = new([
        [
            [
                (70, 241),
                (49, 250),
                (23, 253),
                (-7, 248),
                (-39, 238),
                (-73, 221),
                (-108, 198),
                (-141, 171),
                (-171, 141),
                (-198, 108),
                (-221, 73),
                (-238, 39),
                (-248, 7),
                (-253, -23),
                (-250, -49),
                (-241, -70),
                (-70, -241),
                (-49, -250),
                (-23, -253),
                (7, -248),
                (39, -238),
                (73, -221),
                (108, -198),
                (141, -171),
                (171, -141),
                (198, -108),
                (221, -73),
                (238, -39),
                (248, -7),
                (253, 23),
                (250, 49),
                (241, 70),
            ],
        ],
    ]);

    /// <summary>
    /// The map of <paramref name="seed"/> with Messy's trees and boulders on it (m5b, #132), as its throwaway
    /// generator places them (decisions 437 and 444): on each tile something crosses, a tree on 5 in a hundred and a
    /// boulder on 1, each at a point drawn to the milli-tile in its tile, its mask made from its shape there at five
    /// sub-tiles a side; and its own 300 pairs, as <see cref="Of(int)"/>'s, both ends on tiles no footprint touches so
    /// JPSW, which blocks such a tile whole (decision 433), answers them too.
    /// </summary>
    public static RouteMap Wooded(int seed)
    {
        const int SubTiles = 5;
        var bare = Of(seed, Side, routes: false);
        var random = new Random(seed + 1); // a tool's draw, as above
        var ground = new MapGround(SubTiles, [Tree, Boulder]);
        var masks = new ulong[bare.Costs.Length];
        var objects = new List<MapObject>();
        for (var tile = 0; tile < bare.Costs.Length; tile++)
        {
            if (bare.Costs[tile] == 0)
                continue;
            var roll = random.Next(100);
            if (roll >= 6)
                continue;
            var kind = roll < 5 ? 0 : 1;
            var at = new MapPoint(
                ((tile % Side) * Map.PerTile) + random.Next(Map.PerTile),
                ((tile / Side) * Map.PerTile) + random.Next(Map.PerTile)
            );
            objects.Add(new MapObject(at, kind));
            var footprint = Footprints.Of(SubTiles, ground.Kinds[kind], (at.X, at.Y));
            if (footprint is null)
                continue;
            for (var y = 0; y < footprint.Masks.Height; y++)
            {
                for (var x = 0; x < footprint.Masks.Width; x++)
                {
                    int tx = footprint.From.X + x,
                        ty = footprint.From.Y + y;
                    if (tx >= 0 && ty >= 0 && tx < Side && ty < Side)
                        masks[(ty * Side) + tx] |= footprint.Masks[x, y];
                }
            }
        }
        var woods = new Woods(ground, masks, [.. objects]);
        var wooded = new RouteMap(Side, bare.Costs, [], woods);
        return new RouteMap(Side, bare.Costs, wooded.Near(seed, Pairs, Side, Apart), woods);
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
    /// short ones are <see cref="Near(int, int, int)"/>'s.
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
    public (MapPoint From, MapPoint Goal)[] Near(int seed, int count, int under) => Near(seed, count, under, 1);

    // As above, at least `least` tiles apart the furthest way; on a wooded map, both ends on tiles no footprint touches.
    private (MapPoint From, MapPoint Goal)[] Near(int seed, int count, int under, int least)
    {
        var random = new Random(seed); // a tool's draw, as above
        using var grid = RoutesReport.Made(Search.Jpsw, this, searches: 1); // a masked tile blocked whole
        var pairs = new (MapPoint, MapPoint)[count];
        for (var made = 0; made < pairs.Length; )
        {
            var from = random.Next(Costs.Length);
            int across = (from % Tiles) + random.Next(1 - under, under),
                down = (from / Tiles) + random.Next(1 - under, under);
            if (across < 0 || down < 0 || across >= Tiles || down >= Tiles)
                continue;
            var goal = (down * Tiles) + across;
            var far = Math.Max(Math.Abs((from % Tiles) - across), Math.Abs((from / Tiles) - down));
            if (
                goal == from
                || far < least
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
/// Loum/Tools/Loum.Benchmarks -- routes mosaic</c>, then <c>-- routes jpsw</c>, and each again with <c>woods</c> after
/// it (m5b: the same map with Messy's trees and boulders, <see cref="RouteMap.Wooded"/>), each in its own process so
/// its memory is its own, under <c>systemd-run --user --scope -q -p MemoryMax=...</c>. For the search on
/// <see cref="RouteMap"/>: what building its tables takes; each of the 300 routes' own time, the best of 5 runs,
/// at the median and the 95th percentile, for the whole route, for a walker's first answer, and for a walker
/// asking its way on from turn to turn until it arrives, with how many asks that is; what the routes cost over the
/// cheapest, JPSW's; and what the tables and each search's state hold in memory, read from the kernel's count of
/// the process's resident memory (Linux): a map made for one search, and one made for five, a state being a
/// quarter of what the second holds more. Then decision 436's short routes, 300 pairs under 64 tiles apart on that
/// map and 300 on one drawn tile by tile (<see cref="RouteMap.Scattered"/>): the whole route's and the walk's times,
/// and what each costs over the cheapest, the walk priced stretch by stretch as the walker goes (on a bare map only:
/// "—" on a wooded one, whose stretches between sub-tiles' centres the tiles' prices don't price). Last, decision
/// 468's cuts: the 300 routes walked as a game's walk goes, each answer pulled straight and on from the turn it
/// reached, its turns sharp and then cut (<see cref="TurnCuts"/>), each walk's own time, how many turns a route has,
/// the share cut, and what the cuts take off the walk's effort; and decision 470's wraps: the same walks with each turn
/// wrapped round the obstacle corners it bends at where it can be (<see cref="TurnWraps"/>, the cut where it isn't),
/// against the cut walk, the walk before them, with how many times a route asks its way on.
/// </summary>
internal static class RoutesReport
{
    private const int Runs = 5;

    /// <summary>
    /// A map of <paramref name="routes"/> under <paramref name="search"/>, made for <paramref name="searches"/> of
    /// them at once, with what stands on it when it's wooded.
    /// </summary>
    public static Map Made(Search search, RouteMap routes, int searches)
    {
        var tiles = routes.Tiles;
        if (routes.Standing is not { } woods)
        {
            return search == Search.Mosaic
                ? new Mosaic(tiles, tiles, 1, routes.Costs, searches)
                : new GridMap(tiles, tiles, 1, routes.Costs, searches);
        }
        return search == Search.Mosaic
            ? new Mosaic(tiles, tiles, 1, routes.Costs, searches, woods.Ground, woods.Masks, woods.Objects)
            : new GridMap(tiles, tiles, 1, routes.Costs, searches, woods.Ground, woods.Masks);
    }

    /// <summary>
    /// The report, as a table's rows: on the bare map, or with <paramref name="wooded"/> on the same map with Messy's
    /// trees and boulders (<see cref="RouteMap.Wooded"/>), where the costs are over JPSW's, which blocks a tile under a
    /// footprint whole and so is no longer the cheapest.
    /// </summary>
    public static int Run(Search search, TextWriter output, bool wooded = false)
    {
        var routes = wooded ? RouteMap.Wooded(20261112) : RouteMap.Of(20261112);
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
                $"| {search}{(wooded ? ", wooded" : "")} | {build:F0} | {all.Whole(50):F0} | {all.Whole(95):F0} | {all.First(50):F0} | {all.First(95):F0} | {all.Walked(50):F0} | {all.Walked(95):F0} | {all.Asks:F1} | {all.Over:F2} | {all.Worst:F2} | {(one - state) / 1024.0:F1} | {state:F0} |"
            )
        );
        if (wooded)
        {
            output.WriteLine();
            output.WriteLine(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{routes.Standing!.Objects.Length} trees and boulders, {routes.Standing.Masks.AsValueEnumerable().Count(static mask => mask != 0)} tiles under a footprint; costs over JPSW's, which blocks those whole." // !: wooded
                )
            );
        }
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
        output.WriteLine();
        Cut(output, search, wooded, routes, map);
        return 0;
    }

    // Decision 468's table: the routes walked as a walk goes (`Walk`), sharp then cut, at a goblin's pace, 125; and
    // decision 470's: wrapped round the corners they bend at, the cut where a turn isn't, against the cut alone, the
    // walk as it was before (+5 % at most at the median, its plan says).
    private static void Cut(TextWriter output, Search search, bool wooded, RouteMap routes, Map map)
    {
        var count = routes.Routes.Length;
        double[] sharp = new double[count],
            cut = new double[count],
            wrap = new double[count];
        long turns = 0,
            cuts = 0,
            wrapTurns = 0,
            wraps = 0,
            cutAsks = 0,
            wrapAsks = 0;
        double saved = 0,
            wrapSaved = 0;
        var line = new Priced(map, routes);
        var corners = new Cornered(new RouteCorners(routes, search));
        for (var pair = 0; pair < count; pair++)
        {
            var (from, goal) = routes.Routes[pair];
            sharp[pair] = Best(() => _ = Walk(map, ref line, ref corners, from, goal, TurnCuts.None, false));
            cut[pair] = Best(() => _ = Walk(map, ref line, ref corners, from, goal, TurnCuts.Default, false));
            wrap[pair] = Best(() => _ = Walk(map, ref line, ref corners, from, goal, TurnCuts.Default, true));
            var straight = Walk(map, ref line, ref corners, from, goal, TurnCuts.None, false);
            var walked = Walk(map, ref line, ref corners, from, goal, TurnCuts.Default, false);
            var wrapped = Walk(map, ref line, ref corners, from, goal, TurnCuts.Default, true);
            turns += walked.Turns;
            cuts += walked.Cut;
            wrapTurns += wrapped.Turns;
            wraps += wrapped.Wrapped;
            cutAsks += walked.Asks;
            wrapAsks += wrapped.Asks;
            saved += 100.0 * (straight.Effort - walked.Effort) / straight.Effort;
            wrapSaved += 100.0 * (walked.Effort - wrapped.Effort) / walked.Effort;
        }
        Array.Sort(sharp);
        Array.Sort(cut);
        Array.Sort(wrap);
        output.WriteLine(
            "| turns cut | search | walked sharp µs median | p95 | walked cut µs median | p95 | median, cut over sharp | turns a route | cut, % | effort taken off, mean % |"
        );
        output.WriteLine("| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"| {(wooded ? "wooded" : "bare")} | {search} | {Percentile(sharp, 50):F0} | {Percentile(sharp, 95):F0} | {Percentile(cut, 50):F0} | {Percentile(cut, 95):F0} | {Percentile(cut, 50) / Percentile(sharp, 50):F2}× | {(double)turns / count:F1} | {100.0 * cuts / Math.Max(1, turns):F1} | {saved / count:F2} |"
            )
        );
        output.WriteLine();
        output.WriteLine(
            "| turns wrapped | search | walked cut µs median | p95 | walked wrapped µs median | p95 | median, wrapped over cut | p95, wrapped over cut | asks a route, cut | wrapped | turns a route | wrapped, % | effort taken off the cut walk, mean % |"
        );
        output.WriteLine("| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"| {(wooded ? "wooded" : "bare")} | {search} | {Percentile(cut, 50):F0} | {Percentile(cut, 95):F0} | {Percentile(wrap, 50):F0} | {Percentile(wrap, 95):F0} | {Percentile(wrap, 50) / Percentile(cut, 50):F3}× | {Percentile(wrap, 95) / Percentile(cut, 95):F3}× | {(double)cutAsks / count:F1} | {(double)wrapAsks / count:F1} | {(double)wrapTurns / count:F1} | {100.0 * wraps / Math.Max(1, wrapTurns):F1} | {wrapSaved / count:F2} |"
            )
        );
    }

    // A route walked as a game's walk goes (decisions 415, 420, 468 and 470), from `from` to `goal`: the way on asked
    // from where it is, pulled to the furthest turn a clear line reaches at no more effort than the route's legs, that
    // turn wrapped round the corners it bends at where `wrap` and it can be, else cut by `cuts`, toward the one the walk
    // pulls to from it, and the way on asked again from the wrap's or the cut's last point, or the turn when it stays
    // sharp. Its effort as `line` prices it, how many turns it pulled to that weren't the goal with a turn after them in
    // the answer, how many of those it cut and how many it wrapped, and how many times it asked its way on.
    private static (double Effort, int Turns, int Cut, int Wrapped, int Asks) Walk(
        Map map,
        ref Priced line,
        ref Cornered corners,
        MapPoint from,
        MapPoint goal,
        TurnCuts cuts,
        bool wrap
    )
    {
        Span<MapPoint> turns = stackalloc MapPoint[PathSearches.MostTurns];
        Span<MapPoint> points = stackalloc MapPoint[TurnCuts.MostPoints];
        var at = from;
        double effort = 0;
        int seen = 0,
            cut = 0,
            wrapped = 0,
            asks = 0;
        for (; at != goal && asks < 10_000; asks++)
        {
            var count = map.WayOn(0, at, goal, turns);
            if (count == 0)
                break;
            var (next, reached, into) = Pull(ref line, at, turns[..count]);
            if (next == goal || reached + 1 >= count)
            {
                effort += line.Price(at, next);
                at = next;
                continue;
            }
            seen++;
            var (after, _, onto) = Pull(ref line, next, turns[(reached + 1)..count]);
            // The two sharp legs as the pull priced them, as a game's walk hands them on; walked as they are where one
            // isn't clear.
            var sharp = into < 0 || onto < 0 ? -1 : into + onto;
            var made =
                wrap && sharp >= 0 ? TurnWraps.Wrap(ref line, ref corners, at, next, after, sharp, 0, 125, points) : 0;
            var byWrap = made > 0;
            if (!byWrap && sharp >= 0)
                made = cuts.Cut(ref line, at, next, after, sharp, 125, points);
            if (made == 0)
            {
                effort += line.Price(at, next);
                at = next;
                continue;
            }
            if (byWrap)
                wrapped++;
            else
                cut++;
            effort += line.Price(at, points[0]);
            for (var i = 1; i < made; i++)
                effort += line.Price(points[i - 1], points[i]);
            at = points[made - 1];
        }
        return (effort, seen, cut, wrapped, asks);
    }

    // The benchmark's obstacle corners, near enough a game's (decision 470): its map's cells as Messy's map has them, a
    // tile under a footprint cut into its sub-tiles under the Mosaic and blocked whole under JPSW, an obstacle where
    // nothing crosses it or it costs more than the dearest of a turn's three points'; and under the Mosaic the trees'
    // and boulders' shapes' vertices that bend outward.
    private readonly struct Cornered(RouteCorners corners) : IObstacleCorners
    {
        public ReadOnlySpan<MapPoint> Corners(MapPoint walker, MapPoint turn, MapPoint after) =>
            corners.Find(walker, turn, after);
    }

    // What `Cornered` reads: the map, its objects sorted by row with their shapes' bending vertices, and a scratch the
    // size of Messy's.
    private sealed class RouteCorners
    {
        private readonly RouteMap _routes;
        private readonly bool _bySubTile;
        private readonly MapObject[] _objects;
        private readonly (int X, int Y)[][] _bends;
        private readonly int _reach;
        private readonly MapPoint[] _scratch = new MapPoint[TurnWraps.MostCorners];
        private readonly byte[] _rows;

        public RouteCorners(RouteMap routes, Search search)
        {
            _routes = routes;
            var woods = routes.Standing;
            _bySubTile = search == Search.Mosaic && woods is not null;
            _rows = new byte[GridCorners.RowsRoom(routes.Tiles)];
            _objects = woods is null ? [] : [.. woods.Objects];
            Array.Sort(_objects, static (a, b) => (a.At.Y, a.At.X, a.Kind).CompareTo((b.At.Y, b.At.X, b.Kind)));
            var kinds = woods?.Ground.Kinds ?? [];
            _bends = new (int X, int Y)[kinds.Count][];
            for (var kind = 0; kind < kinds.Count; kind++)
            {
                var kept = new List<(int X, int Y)>();
                for (var shape = 0; shape < kinds[kind].Count; shape++)
                {
                    foreach (var ring in kinds[kind][shape])
                    {
                        long area = 0;
                        for (var i = 0; i < ring.Count; i++)
                            area += Turn((0, 0), ring[i], ring[(i + 1) % ring.Count]);
                        for (var i = 0; area != 0 && i < ring.Count; i++)
                        {
                            var at = Turn(ring[(i + ring.Count - 1) % ring.Count], ring[i], ring[(i + 1) % ring.Count]);
                            if (Math.Sign(at) != Math.Sign(area))
                                continue;
                            kept.Add(ring[i]);
                            _reach = Math.Max(_reach, Math.Max(Math.Abs(ring[i].X), Math.Abs(ring[i].Y)));
                        }
                    }
                }
                _bends[kind] = [.. kept];
            }
        }

        private static long Turn((int X, int Y) a, (int X, int Y) b, (int X, int Y) c) =>
            (((long)b.X - a.X) * ((long)c.Y - b.Y)) - (((long)b.Y - a.Y) * ((long)c.X - b.X));

        public ReadOnlySpan<MapPoint> Find(MapPoint walker, MapPoint turn, MapPoint after)
        {
            var dearest = Math.Max(Cost(walker), Math.Max(Cost(turn), Cost(after)));
            var cells = new Cells(_routes, _bySubTile, dearest);
            var count = GridCorners.Add(ref cells, walker, turn, after, _scratch, 0, _rows);
            if (count < 0)
                return [];
            if (!_bySubTile)
                return _scratch.AsSpan(0, count);
            int left = Math.Min(walker.X, Math.Min(turn.X, after.X)) - _reach,
                right = Math.Max(walker.X, Math.Max(turn.X, after.X)) + _reach,
                top = Math.Min(walker.Y, Math.Min(turn.Y, after.Y)) - _reach,
                bottom = Math.Max(walker.Y, Math.Max(turn.Y, after.Y)) + _reach;
            int low = 0,
                high = _objects.Length;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (_objects[middle].At.Y < top)
                    low = middle + 1;
                else
                    high = middle;
            }
            for (var i = low; i < _objects.Length && _objects[i].At.Y <= bottom; i++)
            {
                var at = _objects[i].At;
                if (at.X < left || at.X > right)
                    continue;
                foreach (var (x, y) in _bends[_objects[i].Kind])
                {
                    var vertex = new MapPoint(at.X + x, at.Y + y);
                    if (!In(walker, turn, after, vertex))
                        continue; // the triangle's alone, as Messy's are
                    if (count == _scratch.Length)
                        return [];
                    _scratch[count++] = vertex;
                }
            }
            return _scratch.AsSpan(0, count);
        }

        // True when `point` is in or on the triangle of `a`, `b` and `c`.
        private static bool In(MapPoint a, MapPoint b, MapPoint c, MapPoint point)
        {
            var orientation = Math.Sign(Cross(a, b, c));
            return orientation != 0
                && Math.Sign(Cross(a, b, point)) * orientation >= 0
                && Math.Sign(Cross(b, c, point)) * orientation >= 0
                && Math.Sign(Cross(c, a, point)) * orientation >= 0;
        }

        private static long Cross(MapPoint a, MapPoint b, MapPoint c) =>
            (((long)b.X - a.X) * ((long)c.Y - a.Y)) - (((long)b.Y - a.Y) * ((long)c.X - a.X));

        // What crossing where `point` is costs: its sub-tile's under the Mosaic where a footprint stands, 0 blocked;
        // its tile's, 0 under a footprint under JPSW.
        private int Cost(MapPoint point)
        {
            int tx = point.X / Map.PerTile,
                ty = point.Y / Map.PerTile;
            var tile = (ty * _routes.Tiles) + tx;
            var mask = _routes.Standing?.Masks[tile] ?? 0;
            if (mask == 0)
                return _routes.Costs[tile];
            if (!_bySubTile)
                return 0;
            var n = _routes.Standing!.Ground.SubTiles; // !: a mask is a wooded map's
            var side = Map.PerTile / n;
            var bit = TileMasks.Bit(n, (point.X % Map.PerTile) / side, (point.Y % Map.PerTile) / side);
            return (mask & bit) != 0 ? 0 : _routes.Costs[tile];
        }
    }

    // The benchmark map's cells as `RouteCorners` reads them.
    private readonly struct Cells(RouteMap routes, bool bySubTile, int dearest) : IGridCells
    {
        public int Width => routes.Tiles;

        public int Height => routes.Tiles;

        public int SubTiles => routes.Standing?.Ground.SubTiles ?? 5;

        public bool Cut(int x, int y, out ulong blocked)
        {
            blocked = bySubTile ? routes.Standing!.Masks[(y * routes.Tiles) + x] : 0; // !: bySubTile is a wooded map's
            return blocked != 0;
        }

        public bool Obstacle(int x, int y)
        {
            var tile = (y * routes.Tiles) + x;
            if (!bySubTile && routes.Standing is { } woods && woods.Masks[tile] != 0)
                return true; // JPSW blocks a tile under a footprint whole
            return Over(routes.Costs[tile]);
        }

        private bool Over(int cost) => cost == 0 || cost > dearest;
    }

    // The furthest of `turns` a walker at `at` pulls to, and its place among them: the first, then each the straight
    // line from `at` reaches clear at no more effort than the turns' legs to it, stopping at the first that fails.
    private static (MapPoint Turn, int Place, long Effort) Pull(
        ref Priced line,
        MapPoint at,
        ReadOnlySpan<MapPoint> turns
    )
    {
        if (!line.Line(at, turns[0], out var legs))
            return (turns[0], 0, -1); // the route's own first leg from an off-centre point: walked as it is
        var (place, effort) = (0, legs);
        for (var i = 1; i < turns.Length; i++)
        {
            if (!line.Line(turns[i - 1], turns[i], out var leg))
                break;
            legs += leg;
            if (!line.Line(at, turns[i], out var straight) || straight > legs)
                break;
            (place, effort) = (i, straight);
        }
        return (turns[place], place, effort);
    }

    // The benchmark's rule for a line, near enough a game's: clear when the map says so (Map.Clear, decision 459), its
    // effort its length in each tile at that tile's cost, in thousandths of a milli-tile so whole numbers compare.
    private readonly struct Priced(Map map, RouteMap routes) : ILineCost
    {
        public bool Line(MapPoint from, MapPoint onto, out long effort)
        {
            effort = 0;
            if (!map.Clear(0, from, onto))
                return false;
            effort = (long)(Price(from, onto) * 1_000);
            return true;
        }

        // The line's length in each tile it crosses times that tile's cost.
        public double Price(MapPoint from, MapPoint onto)
        {
            double dx = onto.X - from.X,
                dy = onto.Y - from.Y;
            var length = Math.Sqrt((dx * dx) + (dy * dy));
            if (length == 0)
                return 0;
            // Where the line crosses each tile's edge, as a share of it: a stretch between two, priced at its middle.
            Span<double> at =
                stackalloc double[2 + (int)(Math.Abs(dx) / Map.PerTile) + (int)(Math.Abs(dy) / Map.PerTile) + 2];
            var count = 0;
            at[count++] = 0;
            Edges(from.X, dx, at, ref count);
            Edges(from.Y, dy, at, ref count);
            at[count++] = 1;
            at[..count].Sort();
            double price = 0;
            for (var i = 1; i < count; i++)
            {
                var middle = (at[i - 1] + at[i]) / 2;
                int x = (int)((from.X + (dx * middle)) / Map.PerTile),
                    y = (int)((from.Y + (dy * middle)) / Map.PerTile);
                price += (at[i] - at[i - 1]) * length * routes.Costs[(y * routes.Tiles) + x];
            }
            return price;
        }

        // The shares of the line, from `start` along `delta`, where it crosses a tile's edge, into `at`.
        private static void Edges(int start, double delta, Span<double> at, ref int count)
        {
            if (delta == 0)
                return;
            var step = Math.Sign(delta);
            var edge = (start / Map.PerTile) + (step > 0 ? 1 : 0);
            for (; ; edge += step)
            {
                var share = ((edge * (double)Map.PerTile) - start) / delta;
                if (share <= 0)
                    continue;
                if (share >= 1)
                    break;
                at[count++] = share;
            }
        }
    }

    // A row of the short routes' table: `routes`' near pairs on `map`, against `cheapest`.
    private static void Short(TextWriter output, Search search, string name, RouteMap routes, Map map, Map cheapest)
    {
        var near = Measured.Of(map, cheapest, routes, routes.Near(20261114, 300, 64));
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"| {name} | {search} | {near.Whole(50):F1} | {near.Whole(95):F1} | {near.Walked(50):F1} | {near.Walked(95):F1} | {near.Asks:F1} | {near.Over:F2} | {near.Worst:F2} | {Cell(near.WalkedOver)} | {Cell(near.WalkedWorst)} |"
            )
        );
    }

    // A percentage's cell: "—" where it isn't measured.
    private static string Cell(double percent) =>
        double.IsNaN(percent) ? "—" : percent.ToString("F2", CultureInfo.InvariantCulture);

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
                _ = cheapest.Route(0, from, goal, points, out var least);
                var dearer = 100.0 * (cost - least) / least;
                over += dearer;
                worst = Math.Max(worst, dearer);
                if (routes.Standing is not null)
                {
                    // Turns at sub-tiles' centres, oblique steps among them: `Walk` prices tiles' alone.
                    (walkedOver, walkedWorst) = (double.NaN, double.NaN);
                    continue;
                }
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
