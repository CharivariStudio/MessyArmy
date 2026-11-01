using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Messy.Game;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

// Every unit's value of every need, with its limits: one chunk per need, as a needs system reads them.
[Read<NeedValue>("$need"), Read<NeedLimits>("$need")]
public readonly partial struct NeedValuesQuery;

/// <summary>The real data, built into a sim and started with two factions (decisions 73 to 75, 105, 112).</summary>
public sealed class MessyStartTests
{
    // Looks into the sim as a system does: the units, and the values they started with.
    private sealed class Census(SystemSetup setup) : ISystem
    {
        private readonly NeedValuesQuery _needs = NeedValuesQuery.Build(setup.World);

        public HashSet<Entity> Units { get; } = [];

        public List<long> Values { get; } = [];

        public void Run(in Tick tick)
        {
            foreach (var chunk in _needs)
            {
                foreach (var unit in chunk.Entities) Units.Add(unit);
                foreach (var need in chunk.NeedValue) Values.Add(need.Value);
            }
        }
    }

    private static GameData Data => GameDataFileTests.Data;

    [Fact]
    public void Two_factions_start_with_their_recruits_and_each_unit_with_its_needs()
    {
        var goblin = Data.Find<FactionEntry>("goblin");
        var orc = Data.Find<FactionEntry>("orc");
        var recruits = Data.Entry(goblin).Recruits.Items.ToArray().Sum(r => r.Value) + Data.Entry(orc).Recruits.Items.ToArray().Sum(r => r.Value);
        using var sim = new Sim(42, Data, MessyStart.Of(Data, goblin, orc));
        Census? census = null;
        sim.Add(setup => census = new Census(setup));

        sim.Step();

        Assert.NotNull(census);
        Assert.Equal(recruits, census.Units.Count);
        Assert.Contains(10_000L, census.Values);   // hunger starts at 100 %
        Assert.Contains(5_000L, census.Values);    // happiness at 50 %
    }

    [Fact]
    public void The_same_faction_twice_is_refused()
    {
        var goblin = Data.Find<FactionEntry>("goblin");

        var error = Assert.Throws<ArgumentException>(() => MessyStart.Of(Data, goblin, goblin));

        Assert.StartsWith("Pick two different factions: goblin is picked twice.", error.Message);
    }
}
