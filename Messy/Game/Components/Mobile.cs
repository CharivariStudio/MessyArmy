using Loum.Ecs;

namespace Messy.Game;

/// <summary>
/// A unit's speed and its route kind (<c>mobile</c>): from the data, never changed. A presenter reads it through a
/// channel (decision 474: its body's disc drawn at its radius, <see cref="MessyTerrains.Radius"/>).
/// </summary>
[Fixed]
public record struct Mobile
{
    /// <summary>Milli-tiles per tick on a terrain costing 1, more than 0.</summary>
    public int Speed;

    /// <summary>
    /// How it moves (decisions 425 and 474): the place of its route kind, its kind of movement and its body, among
    /// those the data's units use (<see cref="MessyTerrains.Used(int)"/>), what the map's routes name its tables by. A
    /// place, not a <c>Ref</c> (S1b): a route kind is no entry of the data, and this is baked again from the data on
    /// every build and load, never saved, so a load across a data edit of the bodies takes the new ones' kinds.
    /// </summary>
    public int Kind;
}
