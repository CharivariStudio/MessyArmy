using Loum.Ecs;

namespace Messy.Game;

/// <summary>
/// How a unit moves, from its <c>mobile</c> trait in the data, never changed in play: its speed and its route kind.
/// A presenter reads each unit's through a channel of the snapshot, <c>Snapshot.Component&lt;Mobile&gt;()</c>: its
/// <see cref="Kind"/> says which of the map's routes and costs are the unit's, and its body's radius, the session's
/// <c>Map.Radius(Kind)</c>, the size to draw it at.
/// </summary>
/// <remarks>Decision 474: a unit's body is a disc of its kind's radius, which the map reads from the data.</remarks>
[Fixed]
public record struct Mobile
{
    /// <summary>
    /// How far it walks a tick on a terrain costing 1, in milli-tiles, more than 0: on a terrain costing 2, half that.
    /// </summary>
    public int Speed;

    /// <summary>
    /// Its route kind, by its place among those the data's units use: its kind of movement (walking, swimming) and its
    /// body's size together. Units of one kind cross the same tiles and take the same routes.
    /// </summary>
    /// <remarks>
    /// Decisions 425 and 474: the place among <c>MessyTerrains.Used(int)</c>, what the map's routes name their tables
    /// by. A place, not a <c>Ref</c> (CSharpRules S1b): a route kind is no entry of the data, and this is baked again
    /// from the data on every build and load, never saved, so a load across a data edit of the bodies takes the new
    /// ones' kinds.
    /// </remarks>
    public int Kind;
}
