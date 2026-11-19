using System.Diagnostics;
using System.Globalization;
using Loum.Core;

namespace Loum.Benchmarks;

/// <summary>
/// What a unit's body costs the routes (decision 474): the routes map of <see cref="RouteMap"/>, bare or with Messy's
/// trees and boulders, built with one kind of movement of radius 0, then with a second of the same costs and a body's
/// radius beside it, as Messy's data makes one more route kind of a body; the build's time, and each kind's whole
/// route's time over the map's 300 pairs, the best of a few runs each. By hand:
/// <c>dotnet run -c Release --project Loum/Tools/Loum.Benchmarks -- bodies [woods] [radius]</c>, one table row a run.
/// </summary>
internal static class BodiesReport
{
    private const int Runs = 3;

    /// <summary>The report's rows, `radius` milli-tiles the body's.</summary>
    public static int Run(bool wooded, int radius, TextWriter output)
    {
        var routes = wooded ? RouteMap.Wooded(20261112) : RouteMap.Of(20261112);
        var tiles = routes.Tiles;
        var ground = routes.Standing?.Ground ?? MapGround.None;
        var masks = routes.Standing?.Masks ?? [];
        var objects = routes.Standing?.Objects ?? [];
        var clock = Stopwatch.StartNew();
        using var one = new Mosaic(tiles, tiles, 1, routes.Costs, 1, ground, masks, objects);
        var oneBuild = clock.Elapsed.TotalMilliseconds;
        var twoGround = new MapGround(ground.SubTiles, ground.Kinds, [0, radius]);
        var twoCosts = new byte[routes.Costs.Length * 2];
        routes.Costs.CopyTo(twoCosts, 0);
        routes.Costs.CopyTo(twoCosts, routes.Costs.Length);
        clock.Restart();
        using var two = new Mosaic(tiles, tiles, 2, twoCosts, 1, twoGround, masks, objects);
        var twoBuild = clock.Elapsed.TotalMilliseconds;
        var (point, pointMissed) = Times(one, 0, routes);
        var (again, _) = Times(two, 0, routes);
        var (body, bodyMissed) = Times(two, 1, routes);
        output.WriteLine(
            "| map | radius | build ms, one kind | two kinds | whole route µs median, point | p95 | the point beside a body | body | p95 | pairs no route of the body answers |"
        );
        output.WriteLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"| {(wooded ? "wooded" : "bare")} | {radius} | {oneBuild:F0} | {twoBuild:F0} | {Percentile(point, 50):F0} | {Percentile(point, 95):F0} | {Percentile(again, 50):F0} | {Percentile(body, 50):F0} | {Percentile(body, 95):F0} | {bodyMissed - pointMissed} |"
            )
        );
        return 0;
    }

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
}
