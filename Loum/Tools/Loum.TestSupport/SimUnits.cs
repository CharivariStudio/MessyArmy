using Loum.Authoring;
using Loum.Core;

namespace Loum.TestSupport;

/// <summary>
/// A game's tests spawning and removing a unit between two ticks, through the sim's Spawning system (decision 507): a
/// test asks as a command's handler would on its tick, and the request is applied at once, as the system's slot would
/// apply it, so a save taken next holds no request waiting. So a game checks what its systems do with a unit new to the
/// world, and with an order for one that has died. Tests' doors only: unlike <see cref="Sim.Send{T}"/>, neither claims
/// the sim, so a call during a tick or from another thread isn't refused.
/// </summary>
public static class SimUnits
{
    /// <summary>
    /// Spawns one unit of <paramref name="entry"/> in <paramref name="sim"/>, between two ticks, with the next
    /// <see cref="SimId"/> (decision 139), as the Spawning system spawns it: made in its final table with its id
    /// (decision 140). Its id.
    /// </summary>
    public static SimId Spawn<T>(Sim sim, Id<T> entry)
        where T : struct, ISpawnData<T>
    {
        ArgumentNullException.ThrowIfNull(sim);
        return sim.Spawning.SpawnNow(entry);
    }

    /// <summary>Removes the unit <paramref name="unit"/> from <paramref name="sim"/>, between two ticks: it has died.</summary>
    /// <exception cref="InvalidOperationException">No living unit has that id.</exception>
    public static void Delete(Sim sim, SimId unit)
    {
        ArgumentNullException.ThrowIfNull(sim);
        sim.Spawning.DespawnNow(unit);
    }
}
