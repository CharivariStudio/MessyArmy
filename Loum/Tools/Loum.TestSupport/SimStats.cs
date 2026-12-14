using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;

namespace Loum.TestSupport;

/// <summary>
/// A game's tests reading and setting a unit's stat between two ticks: a need raised as using a building will raise it
/// (decision 513), before the code that does exists. Tests' doors only: neither claims the sim.
/// </summary>
public static class SimStats
{
    /// <summary>The value of <paramref name="stat"/> on the living unit <paramref name="unit"/>, in sim units, its modifiers applied.</summary>
    /// <exception cref="InvalidOperationException">No living unit has that id, or it holds no such stat.</exception>
    public static int Value(Sim sim, SimId unit, StatKey stat)
    {
        ArgumentNullException.ThrowIfNull(sim);
        ArgumentNullException.ThrowIfNull(stat);
        return sim.World.GetStat(Entity(sim, unit), sim.Content.KeyOf(sim.Content.Data.Stat(stat))).Value;
    }

    /// <summary>
    /// Sets the base value of <paramref name="stat"/> on the living unit <paramref name="unit"/> to <paramref name="value"/>,
    /// in sim units, between two ticks: its zone follows on the next tick's threshold pass, as a system's write would.
    /// </summary>
    /// <exception cref="InvalidOperationException">No living unit has that id, or it holds no such stat.</exception>
    public static void Set(Sim sim, SimId unit, StatKey stat, int value)
    {
        ArgumentNullException.ThrowIfNull(sim);
        ArgumentNullException.ThrowIfNull(stat);
        sim.World.Set(
            Entity(sim, unit),
            sim.Content.KeyOf(sim.Content.Data.Stat(stat)),
            new StatValue { Value = value }
        );
    }

    private static Entity Entity(Sim sim, SimId unit)
    {
        var entity = sim.SpawnSystem.Find(unit);
        return entity.IsNone ? throw new InvalidOperationException($"No living unit has id {unit.Value}.") : entity;
    }
}
