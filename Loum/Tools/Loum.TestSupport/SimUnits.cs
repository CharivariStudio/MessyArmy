using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;

namespace Loum.TestSupport;

/// <summary>
/// A game's tests spawning and removing a unit in play, between two ticks, which nothing of the games does yet (#108):
/// a door to the sim's own spawn, so a game checks what its systems do with a unit new to the world, and with an order
/// for one that has died. Tests' doors only: unlike <see cref="Sim.Send{T}"/>, neither claims the sim, so a call during
/// a tick or from another thread isn't refused.
/// </summary>
public static class SimUnits
{
    /// <summary>
    /// Spawns one unit of <paramref name="entry"/> in <paramref name="sim"/>, between two ticks, with the next
    /// <see cref="SimId"/> (decision 139), as the sim's start spawns it: made in its final table with its id
    /// (decision 140). Its id.
    /// </summary>
    public static SimId Spawn<T>(Sim sim, Id<T> entry)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(sim);
        var state = sim.State.Read();
        var id = new SimId(state.NextSimId);
        state.NextSimId++;
        sim.State.Write(state);
        var into = new Entity[1];
        sim.World.Spawn(sim.Content.PrefabOf(entry), into, new ReadOnlySpan<SimId>(in id));
        return id;
    }

    /// <summary>Removes the unit <paramref name="unit"/> from <paramref name="sim"/>, between two ticks: it has died.</summary>
    /// <exception cref="InvalidOperationException">No living unit has that id.</exception>
    public static void Delete(Sim sim, SimId unit)
    {
        ArgumentNullException.ThrowIfNull(sim);
        var found = Entity.None;
        using (var query = sim.World.Query().With<SimId>(Access.Read).Build())
        {
            foreach (var chunk in query)
            {
                var ids = chunk.Field<SimId>(0);
                for (var i = 0; i < ids.Length && found.IsNone; i++)
                {
                    if (ids[i] == unit)
                        found = chunk.Entities[i]; // B2: the entity's id, no pointer into the chunk
                }
            }
        }
        if (found.IsNone)
            throw new InvalidOperationException($"No living unit has id {unit.Value}.");
        sim.World.Delete(found); // S5: after the loop, as a structural change is
    }
}
