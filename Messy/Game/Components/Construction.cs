using Loum.Ecs;
using Loum.Values;

namespace Messy.Game;

/// <summary>
/// A site's construction: the points its building takes to build and those its builders have put in. A building holds
/// one from its placement until it's built, none when it takes no work: a building that holds none is built. Read it
/// in a channel, <c>Snapshot.Component&lt;Construction&gt;()</c>, to find the sites still to build, which an
/// <see cref="Commands.AssignBuilder"/> names, and to draw how far each has got.
/// </summary>
/// <remarks>
/// #282, <c>constructible</c>'s. Given by <c>ConstructionSystem</c> as the site is placed (decision 510), written by
/// its pass, and taken off once <see cref="Progress"/> reaches <see cref="Points"/>. In points, as the data counts
/// them, so a save loaded under another <c>ticks_per_second</c> keeps what was built, but for <see cref="Part"/>, less
/// than a point. <see cref="Points"/> is fixed at placement: a data edit since, under a dev load or a hot reload,
/// doesn't reach a placed site, as a save holds what was true then. <see cref="Part"/> sums the builders'
/// <c>builder.rate</c> (hundredths of a point a second) each tick, a point at <see cref="Bounded.Scale"/> × ticks per
/// second, so nothing a slow builder adds is lost.
/// </remarks>
/// <param name="Points">
/// What it takes, in points: its building's <c>constructible.points</c> when it was placed.
/// </param>
/// <param name="Progress">The points built so far, 0 to <see cref="Points"/>.</param>
/// <param name="Part">The sim's own count of the next point being built, less than a point: draw from Progress.</param>
/// <param name="Started">
/// True once its builders at the site were as many of each family as its building requires: it goes on with whoever
/// is there.
/// </param>
[State]
public record struct Construction(long Points, long Progress, long Part, bool Started);
