using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// A unit's level in one state, <c>(StateLevel, hunger_level)</c> (decision 159): the index of the
/// state's level it's in, -1 before its first tick (decision 161). Kept by Loum's levels pass,
/// read by systems and by the snapshot; a level's changes are <see cref="LevelChanged"/> events.
/// </summary>
[State]
public readonly record struct StateLevel
{
    internal StateLevel(int index) => Index = index;

    /// <summary>The level, from 0 (the state's first) up; -1 for none yet.</summary>
    public int Index { get; }

    /// <summary>No level yet: what every prefab holds, so each unit enters its first.</summary>
    internal static StateLevel None => new(-1);
}

/// <summary>
/// A unit changed level in a state (decisions 159, 161 and 162): published by the levels pass,
/// read by grants, events and presenters.
/// </summary>
/// <param name="Entity">The unit.</param>
/// <param name="Unit">Its stable id, for a save or a presenter; <c>default</c> for an entity the sim didn't number.</param>
/// <param name="State">The state's place among the data's states (<c>data.Ids&lt;StateEntry&gt;()</c>).</param>
/// <param name="From">The level it left, -1 for none (its first, decision 161).</param>
/// <param name="To">The level it entered.</param>
public readonly record struct LevelChanged(Entity Entity, SimId Unit, int State, int From, int To);
