using Loum.Ecs;
using Loum.Values;

namespace Messy.Game;

/// <summary>
/// A site's construction (#282), <c>constructible</c>'s: the points it takes and those its builders have put in. Given
/// by <see cref="Systems.ConstructionSystem"/> as the site is placed (decision 510), written by its pass, and taken off
/// once <see cref="Progress"/> reaches <see cref="Points"/>: a placed building holding none is built, one of
/// <c>points: 0</c> as it's placed. In points, as the data counts them, so a save loaded under another
/// <c>ticks_per_second</c> keeps what was built, but for <see cref="Part"/>, less than a point.
/// </summary>
/// <param name="Points">What it takes: <c>constructible.points</c> when it was placed. Fixed then: a data edit since,
/// under a dev load or a hot reload, doesn't reach a placed site, as a save holds what was true then.</param>
/// <param name="Progress">The points built, 0 to <see cref="Points"/>.</param>
/// <param name="Part">The part of the next point built: its builders' <c>builder.rate</c> (hundredths of a point per
/// second) summed each tick, a point at <see cref="Bounded.Scale"/> × ticks per second, so nothing a slow builder adds
/// is lost.</param>
/// <param name="Started">Its builders at the site once filled <c>requires.families</c>: it goes on with whoever is
/// there.</param>
[State]
public record struct Construction(long Points, long Progress, long Part, bool Started);
