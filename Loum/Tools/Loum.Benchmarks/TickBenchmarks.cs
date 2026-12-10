using BenchmarkDotNet.Attributes;

namespace Loum.Benchmarks;

/// <summary>
/// One tick of a system over every unit: through a generated query (the way systems run), by chunk and
/// by row (decision 510), and one entity at a time through Get and Set (the way they shouldn't), to
/// show the gaps. Each must report 0 bytes allocated.
/// </summary>
[MemoryDiagnoser]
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
        foreach (var chunk in _needs.Chunks)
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
        foreach (var chunk in _move.Chunks)
        {
            var speeds = chunk.Speed;
            var positions = chunk.Position;
            for (var i = 0; i < positions.Length; i++)
                positions[i].X += speeds[i].MilliTilesPerTick;
        }
    }

    /// <summary>As <see cref="Needs"/>, row by row (decision 510): each row's need and its prefab's limits by reference.</summary>
    [Benchmark]
    public void NeedsByRow()
    {
        foreach (var row in _needs)
            row.NeedValue.Value = Math.Min(row.NeedValue.Value + row.NeedLimits.PerTick, row.NeedLimits.Max);
    }

    /// <summary>As <see cref="NeedsByRow"/>, each row's references bound once: what a pass reading a term often writes.</summary>
    [Benchmark]
    public void NeedsByRowBound()
    {
        foreach (var row in _needs)
        {
            ref var need = ref row.NeedValue;
            var limits = row.NeedLimits;
            need.Value = Math.Min(need.Value + limits.PerTick, limits.Max);
        }
    }

    /// <summary>As <see cref="Move"/>, row by row (decision 510).</summary>
    [Benchmark]
    public void MoveByRow()
    {
        foreach (var row in _move)
            row.Position.X += row.Speed.MilliTilesPerTick;
    }

    /// <summary>As <see cref="MoveByRow"/>, each row's references bound once.</summary>
    [Benchmark]
    public void MoveByRowBound()
    {
        foreach (var row in _move)
        {
            ref var position = ref row.Position;
            var speed = row.Speed;
            position.X += speed.MilliTilesPerTick;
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
