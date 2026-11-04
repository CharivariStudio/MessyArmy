using BenchmarkDotNet.Attributes;
using Loum.Core;
using Loum.Ecs;
using Loum.Values;

namespace Loum.Benchmarks;

/// <summary>
/// The threshold pass's thresholds on a tick with no change (decision 217): every unit's hunger
/// checked against 1 or 4 thresholds in one pass, each a hidden trait's bit kept as its margin's
/// memory. Must report 0 bytes allocated. At 1 and 4 threads (decision 182).
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001",
    Justification = "BenchmarkDotNet disposes it in the cleanup it calls."
)]
public class ThresholdBenchmarks
{
    private World _world = null!; // set by [GlobalSetup] before any benchmark runs
    private ThresholdsSystem _thresholds = null!;
    private Workers _workers = null!;

    [Params(1, 4)]
    public int Threads { get; set; }

    [Params(1_000, 10_000, 100_000, 1_000_000)]
    public int Count { get; set; }

    /// <summary>How many thresholds hunger has: one pass for all of them.</summary>
    [Params(1, 4)]
    public int Thresholds { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new World();
        LoumComponents.Register(_world);
        Loum.LoumComponents.Register(_world);
        var bits = new TraitBits(_world, traits: 0, entries: 1, whiles: 0, thresholds: Thresholds);
        var hunger = _world.CreateEntity();
        var goblin = _world.CreatePrefab("units::goblin");
        StatColumns.Set(_world, goblin, hunger, 5_000, new Limits(0, 10_000, Rate.Never));
        _world.SetWords(goblin, bits.Own, new ulong[bits.Own.Words]);
        _world.SetWords(goblin, bits.Seen, new ulong[bits.Seen.Words]);
        _world.Spawn(goblin, new Entity[Count]);
        _workers = new Workers(Threads);
        var events = new SimEvents(_workers.Count);
        var path = new Loum.Authoring.Stat("needs", "hunger"); // for messages only
        var thresholds = new SimContent.ThresholdInfo[Thresholds];
        for (var i = 0; i < Thresholds; i++)
            thresholds[i] = new SimContent.ThresholdInfo(hunger, i % 2 == 0, 2_000 * (i + 1), 200, i, path);
        _thresholds = new ThresholdsSystem(
            _world,
            [],
            events.Add<ZoneChanged>(),
            new StatMarks(),
            _workers,
            bits,
            thresholds: thresholds
        );
        _thresholds.Run(default); // every bit placed: the ticks measured change nothing
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _world.Dispose();
        _workers.Dispose();
    }

    /// <summary>Every unit's thresholds checked: no bit changes.</summary>
    [Benchmark]
    public void Check() => _thresholds.Run(default);
}
