using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Core;

namespace Loum.Tests.Save;

/// <summary>Loads of sims of Loum's own test data, with no game's systems: two types of stats, as the save benchmark's.</summary>
public sealed class LoadTests : IDisposable
{
    private const string Text = """
        sim: { ticks_per_second: 20 }
        families: { types: { brute: { traits: {} } } }
        factions: { types: { goblin: { is: brute, traits: {} }, orc: { is: brute, traits: {} } } }
        units:
          types:
            grunt: { is: goblin, traits: { include: [ a, b ] } }
            brute: { is: orc, traits: { include: [ a, b ] } }
        traits:
          types:
            a: { stats: { value: { start: 50, max: 100, margin: 2, decay: { amount: 1, every: 3s }, zones: { low: { from: 0 }, high: { from: 50 } } } } }
            b: { stats: { value: { start: 50, max: 100, decay: { amount: 1, every: 5s } } } }
        """;

    private static readonly GameData Data = TestSims.Load(Text);

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("loum-load-");

    public void Dispose() => _folder.Delete(recursive: true);

    private static Sim New(int count)
    {
        var start = SimStart
            .Empty.Spawn(Data.Find<Loum.Tests.Authoring.UnitEntry>("grunt"), count / 2)
            .Spawn(Data.Find<Loum.Tests.Authoring.UnitEntry>("brute"), count - (count / 2));
        return new Sim(1, Data, start, threads: 1);
    }

    // On the sim's thread, which an await would leave.
    private string Saved(Sim sim)
    {
        var path = Path.Combine(_folder.FullName, "a.sav");
        using var capture = sim.Capture();
        capture.WriteAsync(path).GetAwaiter().GetResult();
        return path;
    }

    // Every value and remainder anywhere in its range, as the save benchmark sets them: a remainder within its period,
    // as play keeps it, and 0 for a whole rate's, whose rebuild gives it its phase again (decision 143).
    private static void Randomize(Sim sim)
    {
        var random = new Random(1);
        foreach (var name in (string[])["a", "b"])
        {
            var stat = sim.Content.KeyOf(Data.Stat(new StatKey(name, "value")));
            using var values = sim.World.Query().With<StatValue>(stat, Access.ReadWrite).Build();
            foreach (var chunk in values)
            {
                foreach (ref var value in chunk.Ints<StatValue>(0))
                    value = random.Next(0, 10_000);
            }
            using var left = sim
                .World.Query()
                .With<StatAcc>(stat, Access.ReadWrite)
                .With<StatEvery>(stat, Access.Read)
                .Build();
            foreach (var chunk in left)
            {
                var every = chunk.Ints<StatEvery>(1);
                var acc = chunk.Ints<StatAcc>(0);
                for (var i = 0; i < acc.Length; i++)
                    acc[i] = random.Next(0, 20) % Math.Max(1, every[i]);
            }
        }
    }

    [Fact]
    public void A_sim_whose_values_moved_anywhere_in_their_ranges_loads_with_its_checksum()
    {
        using var sim = New(100);
        sim.Step();
        Randomize(sim);
        sim.Step();
        var path = Saved(sim);

        var load = Sim.Load(path, Data, SaveCheck.Strict, static _ => { }, threads: 1);

        Assert.Null(load.Refusal);
        using var loaded = load.Sim!; // !: no refusal, a sim
        Assert.Equal(sim.Checksum(), loaded.Checksum());
    }
}
