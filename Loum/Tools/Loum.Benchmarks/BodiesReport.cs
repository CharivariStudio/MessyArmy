using System.Diagnostics;
using System.Globalization;
using Loum.Core;

namespace Loum.Benchmarks;

/// <summary>
/// What units' bodies cost the routes (decision 474): the routes map of <see cref="RouteMap"/>, bare or with Messy's
/// trees and boulders, built with one kind of movement of radius 0, then with as many kinds of the same costs as the
/// radii given, each a route kind as Messy's data makes one of a (kind of movement, body) pair: 0 and 400 unless said,
/// a point beside a body, or Messy's own, <c>200 400</c>, two bodies and no point (#213). The build's time and the
/// process's resident memory it took, and each kind's whole route's time over the map's 300 pairs, the best of a few
/// runs each. By hand: <c>dotnet run -c Release --project Loum/Tools/Loum.Benchmarks -- bodies [woods] [radius...]</c>,
/// one radius alone the body beside a point, one table row a kind.
/// </summary>
internal static class BodiesReport
{
    private const int Runs = 3;

    /// <summary>The report's rows, the second map's kinds of <paramref name="radii"/> milli-tiles.</summary>
    public static int Run(bool wooded, int[] radii, TextWriter output)
    {
        var routes = wooded ? RouteMap.Wooded(RouteDraws.Seed) : RouteMap.Of(RouteDraws.Seed);
        var tiles = routes.Tiles;
        var ground = routes.Standing?.Ground ?? MapGround.None;
        var masks = routes.Standing?.Masks ?? [];
        var objects = routes.Standing?.Objects ?? [];
        var resident = Resident();
        var clock = Stopwatch.StartNew();
        using var one = new Mosaic(tiles, tiles, 1, routes.Costs, 1, ground, masks, objects);
        var oneBuild = clock.Elapsed.TotalMilliseconds;
        var oneKb = Resident() - resident;
        var manyGround = new MapGround(ground.SubTiles, ground.Kinds, radii);
        var manyCosts = new byte[routes.Costs.Length * radii.Length];
        for (var kind = 0; kind < radii.Length; kind++)
            routes.Costs.CopyTo(manyCosts, routes.Costs.Length * kind);
        resident = Resident();
        clock.Restart();
        using var many = new Mosaic(tiles, tiles, radii.Length, manyCosts, 1, manyGround, masks, objects);
        var manyBuild = clock.Elapsed.TotalMilliseconds;
        var manyKb = Resident() - resident;
        var (point, pointMissed) = Times(one, 0, routes);
        output.WriteLine(
            "| map | routes | kind's radius | build ms | resident MB | whole route µs median | p95 | pairs no route answers |"
        );
        output.WriteLine("| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |");
        var name = wooded ? "wooded" : "bare";
        Row(output, name, "one kind", 0, oneBuild, oneKb, point, pointMissed);
        for (var kind = 0; kind < radii.Length; kind++)
        {
            var (times, missed) = Times(many, kind, routes);
            var built = kind == 0 ? $"{radii.Length} kinds" : "";
            Row(output, name, built, radii[kind], kind == 0 ? manyBuild : -1, kind == 0 ? manyKb : -1, times, missed);
        }
        return 0;
    }

    // A row of the table: the build's time and memory written on a map's first row only (-1 on the others).
    private static void Row(
        TextWriter output,
        string map,
        string routes,
        int radius,
        double build,
        long kb,
        double[] times,
        int missed
    ) =>
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"| {map} | {routes} | {radius} | {(build < 0 ? "" : build.ToString("F0", CultureInfo.InvariantCulture))} | {(kb < 0 ? "" : (kb / 1024.0).ToString("F1", CultureInfo.InvariantCulture))} | {Percentile(times, 50):F0} | {Percentile(times, 95):F0} | {missed} |"
            )
        );

    // Each pair's whole route of `kind` on `map`, the best of a few runs, sorted, in µs; and how many pairs had none.
    private static (double[] Sorted, int Missed) Times(Map map, int kind, RouteMap routes)
    {
        var points = new MapPoint[8_192];
        var times = new double[routes.Routes.Length];
        var missed = 0;
        for (var pair = 0; pair < times.Length; pair++)
        {
            var (from, goal) = routes.Routes[pair];
            var best = double.MaxValue;
            var count = 0;
            for (var run = 0; run < Runs; run++)
            {
                var started = Stopwatch.GetTimestamp();
                count = map.Route(kind, from, goal, points, out _);
                best = Math.Min(best, Stopwatch.GetElapsedTime(started).TotalMicroseconds);
            }
            times[pair] = best;
            missed += count == 0 ? 1 : 0;
        }
        Array.Sort(times);
        return (times, missed);
    }

    private static double Percentile(double[] sorted, int percent) =>
        sorted[Math.Min(sorted.Length - 1, sorted.Length * percent / 100)];

    // The process's resident memory now, in KB, as the kernel counts it (Linux; 0 elsewhere).
    private static long Resident()
    {
        if (!File.Exists("/proc/self/status"))
            return 0;
        foreach (var line in File.ReadLines("/proc/self/status"))
        {
            if (line.StartsWith("VmRSS:", StringComparison.Ordinal))
                return long.Parse(line.AsSpan(6).Trim().ToString().Split(' ')[0], CultureInfo.InvariantCulture);
        }
        return 0;
    }
}
