using BenchmarkDotNet.Attributes;
using Loum.Core;
using Loum.Ecs;
using Loum.Values;

namespace Loum.Benchmarks;

/// <summary>
/// The threshold pass with a template's watched average (decisions 197 and 258): every unit's zone
/// in one gauge, on a tick with no change, with or without its faction's average of the gauge's
/// stat taken too (each part's values summed into its worker's slot for its type, added up after
/// the barrier, the template's zone checked). Grouped by unit type either way, as a sim's gauge
/// queries are: the difference is what watching costs. Must report 0 bytes allocated. At 1 and 4
/// threads (decision 182).
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001",
    Justification = "BenchmarkDotNet disposes it in the cleanup it calls."
)]
public class AverageBenchmarks
{
    private World _world = null!; // set by [GlobalSetup] before any benchmark runs
    private ThresholdsSystem _thresholds = null!;
    private Workers _workers = null!;
    private SimEvents _events = null!;

    [Params(1, 4)]
    public int Threads { get; set; }

    [Params(1_000_000)]
    public int Count { get; set; }

    /// <summary>With the faction's average of happiness watched, every unit feeding it.</summary>
    [Params(false, true)]
    public bool Watched { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new World();
        LoumComponents.Register(_world);
        Loum.LoumComponents.Register(_world);
        var bits = new TraitBits(_world, traits: 3, entries: 1, whiles: 0); // the gauge's zones' traits
        var companions = new Companions(_world, bits.TraitCount, bits.Template.Words, scopes: []);
        var happiness = _world.CreateEntity();
        var gauge = _world.CreateEntity();
        var faction = _world.CreateEntity(); // the template's companion
        _world.SetWords(faction, companions.Live, new ulong[companions.Live.Words]);
        _world.Set(faction, gauge, TemplateAverage.Empty);
        var goblin = _world.CreatePrefab("units::goblin");
        _world.Set(goblin, new OwnPrefab(goblin));
        _world.Add(goblin, companions.Type, faction); // its type, the template watched (decision 258)
        StatColumns.Set(_world, goblin, happiness, 7_000, new Limits(0, 10_000, Rate.Never));
        _world.Set(goblin, gauge, GaugeZone.None);
        _world.SetWords(goblin, bits.Own, new ulong[bits.Own.Words]);
        _world.Spawn(goblin, new Entity[Count]);
        _workers = new Workers(Threads);
        _events = new SimEvents(_workers.Count);
        SimContent.AverageInfo[] averages = Watched ? [new(faction, 0, typeof(object), 0)] : [];
        _thresholds = new ThresholdsSystem(
            _world,
            [new SimContent.GaugeInfo(gauge, happiness, [0, 2_000, 5_000], 200, [0, 1, 2]) { ZoneTraits = [0, 1, 2] }],
            _events.Add<ZoneChanged>(),
            new StatMarks(),
            _workers,
            bits,
            averages: averages,
            types: new SimContent.AverageTypes(
                new Dictionary<Entity, int> { [faction] = 0 },
                [
                    [Watched],
                ],
                [
                    [0],
                ],
                [0], // its own units
                [
                    [],
                ] // nothing below it
            ),
            averageChanges: _events.Add<TemplateZoneChanged>(),
            type: companions.Type
        );
        _thresholds.Run(default); // every unit placed, the average's zone entered: the ticks measured change nothing
        _events.NextTick();
        if (Watched && _world.Get<TemplateAverage>(faction, gauge).Count != Count)
        {
            throw new InvalidOperationException(
                "The watched average doesn't count every unit: the run would measure less than it says."
            );
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _world.Dispose();
        _workers.Dispose();
    }

    /// <summary>Every unit's zone checked, and the average taken when watched: no zone changes.</summary>
    [Benchmark]
    public void Zones() => _thresholds.Run(default);
}
