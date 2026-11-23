using BenchmarkDotNet.Attributes;
using Loum.Core;

namespace Loum.Benchmarks;

/// <summary>
/// <see cref="RouteMap"/>'s routes asked of <see cref="PathSearches"/> and taken a tick later (decision 415), on
/// <see cref="PathWorkers"/> path workers beside the sim's thread: one operation is a tick that takes the last tick's
/// <see cref="Asks"/> answers and asks as many more, the workers woken for them (#191). A few asks a tick time the
/// wakes and the handover; 300 time the searches shared out, as a mass order. Must report 0 bytes allocated.
/// </summary>
[MemoryDiagnoser]
public class RoutesOnWorkersBenchmarks
{
    private RouteMap _routes = null!; // set by [GlobalSetup] before any benchmark runs
    private Map _map = null!; // as above
    private PathSearches _searches = null!; // as above
    private readonly MapPoint[] _turns = new MapPoint[PathSearches.MostTurns];
    private long _tick;

    /// <summary>Path workers beside the sim's thread: 0 searches every route on it as its answer is due.</summary>
    [Params(0, 3)]
    public int PathWorkers { get; set; }

    /// <summary>Requests asked a tick.</summary>
    [Params(4, 300)]
    public int Asks { get; set; }

    /// <summary>Draws the map, builds the Mosaic's tables on it, and asks the first tick's routes.</summary>
    [GlobalSetup]
    public void Setup()
    {
        _routes = RouteMap.Of(RouteDraws.Seed);
        _map = RoutesReport.Made(Search.Mosaic, _routes, searches: PathWorkers + 1);
        _searches = new PathSearches(PathWorkers);
        _tick = 1;
        _searches.Deliver(new Tick(_tick));
        Ask();
    }

    /// <summary>Stops the workers and frees the map.</summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        _searches.Dispose();
        _map.Dispose();
    }

    /// <summary>A tick: the last tick's answers taken, as many routes asked for the next.</summary>
    [Benchmark]
    public int Tick()
    {
        _searches.Deliver(new Tick(++_tick));
        var turns = 0;
        for (var i = 0; i < Asks; i++)
        {
            var (from, goal) = Route(_tick - 1, i); // asked on the tick before
            turns += _searches.Answer(new SimId(i + 1), _map, 0, from, goal, _turns);
        }
        Ask();
        return turns;
    }

    // This tick's routes asked, due on the next: the next `Asks` of the 300 each tick.
    private void Ask()
    {
        for (var i = 0; i < Asks; i++)
        {
            var (from, goal) = Route(_tick, i);
            _searches.Ask(_tick + 1, new SimId(i + 1), _map, 0, from, goal);
        }
    }

    // The `i`th route asked on `tick`.
    private (MapPoint From, MapPoint Goal) Route(long tick, int i) =>
        _routes.Routes[(int)(((tick * Asks) + i) % _routes.Routes.Length)];
}
