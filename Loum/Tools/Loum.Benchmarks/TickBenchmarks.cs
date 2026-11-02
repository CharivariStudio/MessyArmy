using BenchmarkDotNet.Attributes;

namespace Loum.Benchmarks;

/// <summary>
/// One tick of a system over every unit: through a generated query (the way systems run), and one
/// entity at a time through Get and Set (the way they shouldn't), to show the gap. Each must report
/// 0 bytes allocated.
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001",
    Justification = "BenchmarkDotNet disposes it in the cleanup it calls."
)]
public class TickBenchmarks
{
    private Units _units = null!; // set by [GlobalSetup] before any benchmark runs
    private NeedsQuery _needs;
    private MoveQuery _move;

    [Params(1_000, 10_000, 100_000, 1_000_000)]
    public int Count { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _units = new Units(Count);
        _needs = NeedsQuery.Build(_units.World);
        _move = MoveQuery.Build(_units.World);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _needs.Dispose();
        _move.Dispose();
        _units.Dispose();
    }

    /// <summary>Both needs of every unit grow, capped by the prefab's shared limits.</summary>
    [Benchmark(Baseline = true)]
    public void Needs()
    {
        foreach (var chunk in _needs)
        {
            ref readonly var limits = ref chunk.NeedLimits;
            foreach (ref var need in chunk.NeedValue)
                need.Value = Math.Min(need.Value + limits.PerTick, limits.Max);
        }
    }

    /// <summary>Every unit moves by its own speed.</summary>
    [Benchmark]
    public void Move()
    {
        foreach (var chunk in _move)
        {
            var speeds = chunk.Speed;
            var positions = chunk.Position;
            for (var i = 0; i < positions.Length; i++)
                positions[i].X += speeds[i].MilliTilesPerTick;
        }
    }

    /// <summary>The hunger of every unit, read and written one unit at a time: two native calls each.</summary>
    [Benchmark]
    public void NeedsOneByOne()
    {
        var world = _units.World;
        var hunger = _units.Hunger;
        foreach (var unit in _units.All)
        {
            var need = world.Get<NeedValue>(unit, hunger);
            world.Set(unit, hunger, new NeedValue { Value = need.Value + 3 });
        }
    }
}
