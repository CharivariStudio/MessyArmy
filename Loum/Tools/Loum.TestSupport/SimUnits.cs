using Loum.Authoring;
using Loum.Core;

namespace Loum.TestSupport;

/// <summary>
/// A game's tests spawning and removing a unit between two ticks, through the sim's SpawnSystem (decision 507): a
/// test asks as a command's handler would on its tick, and the request is applied at once, as the system's slot would
/// apply it, so a save taken next holds no request waiting. So a game checks what its systems do with a unit new to the
/// world, and with an order for one that has died. Tests' doors only: unlike <see cref="Sim.Send{T}"/>, neither claims
/// the sim, so a call during a tick or from another thread isn't refused.
/// </summary>
public static class SimUnits
{
    /// <summary>
    /// Spawns one unit of <paramref name="entry"/> in <paramref name="sim"/>, between two ticks, with the next
    /// <see cref="SimId"/> (decision 139), as the SpawnSystem spawns it: made in its final table with its id
    /// (decision 140). Its id.
    /// </summary>
    public static SimId Spawn<T>(Sim sim, Id<T> entry)
        where T : struct, ISpawnData<T>
    {
        ArgumentNullException.ThrowIfNull(sim);
        return sim.SpawnSystem.SpawnNow(entry);
    }

    /// <summary>
    /// The entry the living unit <paramref name="unit"/> of <paramref name="sim"/> was spawned from, as the data names it,
    /// <c>buildings.warehouse</c>: what a game's test asks of an entity its systems spawned. Null for no living unit, or
    /// one spawned from no entry.
    /// </summary>
    public static string? TemplateOf(Sim sim, SimId unit)
    {
        ArgumentNullException.ThrowIfNull(sim);
        var entity = sim.SpawnSystem.Find(unit);
        return entity.IsNone ? null : sim.Content.EntryNameOf(sim.World, entity);
    }

    /// <summary>
    /// The <see cref="SimId"/> the next spawn of <paramref name="sim"/> takes (decision 139): what a game's test names a
    /// unit by in a command sent on the tick a command before it spawns the unit.
    /// </summary>
    public static SimId Next(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        return new SimId(sim.World.Get<SimState>(sim.State.Entity).NextSimId);
    }

    /// <summary>
    /// Gives the unit <paramref name="unit"/> of <paramref name="sim"/> <paramref name="value"/> of a [State], between two
    /// ticks, as a command's handler would on its tick, applied at once: what a game's systems give in play, on an entity
    /// a test spawned (a site's construction).
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// As <see cref="SpawnSystem.Add{T}(SimId, in T)"/>'s: <typeparamref name="T"/> isn't a [State] a game gives, or no
    /// living unit has that id.
    /// </exception>
    public static void Add<T>(Sim sim, SimId unit, in T value)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(sim);
        sim.SpawnSystem.AddNow(unit, value);
    }

    /// <summary>Removes the unit <paramref name="unit"/> from <paramref name="sim"/>, between two ticks: it has died.</summary>
    /// <exception cref="InvalidOperationException">No living unit has that id.</exception>
    public static void Delete(Sim sim, SimId unit)
    {
        ArgumentNullException.ThrowIfNull(sim);
        sim.SpawnSystem.DespawnNow(unit);
    }
}
