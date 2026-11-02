using BenchmarkDotNet.Attributes;
using Loum.Core;
using Loum.Ecs;
using Loum.Values;

namespace Loum.Benchmarks;

/// <summary>
/// Loum's levels pass on a tick with no change (decision 159): every unit's level in two states,
/// checked against its stat with the margin. Must report 0 bytes allocated.
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001",
    Justification = "BenchmarkDotNet disposes it in the cleanup it calls."
)]
public class LevelsBenchmarks
{
    private World _world = null!; // set by [GlobalSetup] before any benchmark runs
    private LevelsSystem _levels = null!;

    [Params(1_000, 10_000, 100_000, 1_000_000)]
    public int Count { get; set; }

    /// <summary>With a value modifier on every unit: each value read with it (decision 152), no fast path.</summary>
    [Params(false, true)]
    public bool Modified { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new World();
        LoumComponents.Register(_world);
        Loum.LoumComponents.Register(_world);
        var hunger = _world.CreateEntity();
        var sleep = _world.CreateEntity();
        var hungerLevel = _world.CreateEntity();
        var rest = _world.CreateEntity();
        var goblin = _world.CreatePrefab("units::goblin");
        StatColumns.Set(_world, goblin, hunger, 10_000, new Limits(0, 10_000, Rate.Never));
        StatColumns.Set(_world, goblin, sleep, 7_000, new Limits(0, 10_000, Rate.Never));
        _world.Set(goblin, hungerLevel, StateLevel.None);
        _world.Set(goblin, rest, StateLevel.None);
        if (Modified)
        {
            _world.Set(goblin, hunger, new StatFlat { Value = 100 });
            _world.Set(goblin, sleep, new StatFlat { Value = 100 });
        }
        _world.Spawn(goblin, new Entity[Count]);
        var events = new SimEvents();
        _levels = new LevelsSystem(
            _world,
            [
                new SimContent.StateInfo(hungerLevel, hunger, [0, 2_000, 5_000], 200),
                new SimContent.StateInfo(rest, sleep, [0, 2_000, 5_000], 200),
            ],
            events.Add<LevelChanged>()
        );
        _levels.Run(default); // every unit placed: the ticks measured change nothing
        events.NextTick();
    }

    [GlobalCleanup]
    public void Cleanup() => _world.Dispose();

    /// <summary>Both states of every unit checked: no level changes.</summary>
    [Benchmark]
    public void Levels() => _levels.Run(default);
}
