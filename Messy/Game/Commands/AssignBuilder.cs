using Loum.Core;

namespace Messy.Game.Commands;

/// <summary>
/// Sets a unit to build a site, a building placed and not built yet: the player's build order. It runs at the start of
/// the next tick. The order replaces what the unit was doing: the unit walks to its spot, the tile just past the
/// site's footprint in its middle column (before it when that's off the map), and works there. The site starts once
/// its builders at their spots are as many of each family as its building requires, at once when it requires none,
/// then goes on with whoever is there until it's built. A unit busy with something more pressing, as seeing to a
/// need, finishes that first. An order the sim refuses comes back as a rejection whose reason is a
/// <see cref="BuilderRefusal"/>: refused for the unit or the site, it changes nothing; refused
/// <see cref="BuilderRefusal.Unreachable"/>, it has still ended what the unit was doing, as the last order given.
/// </summary>
/// <remarks>
/// #282. Sent through the session: <c>session.Send(new AssignBuilder(unit, site))</c>. A <c>BuildJob</c> on the task
/// layer (decision 513), replacing the unit's task as any order does. This summary and the parameters are the
/// console's help for <c>assign_builder</c>.
/// </remarks>
/// <param name="Unit">The unit, by its id: one holding the trait <c>builder</c>.</param>
/// <param name="Site">The site, by its id: a building <see cref="PlaceBuilding"/> placed, not built yet.</param>
[Refusals(typeof(BuilderRefusal))]
public readonly record struct AssignBuilder(SimId Unit, SimId Site);

/// <summary>
/// Why the sim refused an <see cref="AssignBuilder"/>: its rejection's <see cref="CommandRejected.Reason"/>, as an int.
/// </summary>
public enum BuilderRefusal
{
    /// <summary>No living unit has that id: it died, never was, or is being removed on that tick.</summary>
    NoSuchUnit = 1,

    /// <summary>
    /// The unit can't build: it lacks what the data's build job requires, the trait <c>builder</c>.
    /// </summary>
    NotABuilder = 2,

    /// <summary>
    /// No building placed on the map has that id: none was, it's gone or being removed on that tick, or the id is a
    /// unit's.
    /// </summary>
    NoSuchSite = 3,

    /// <summary>
    /// No route leads from where the unit stands to its spot beside the site: it's across water, say, or walled off.
    /// The order has still ended what the unit was doing. A unit seeing to a need, whose order waits, is told nothing:
    /// if no route is left once it's done, its build order ends then, with no rejection.
    /// </summary>
    /// <remarks>
    /// Decision 513: the build job, started, ends cancelled on the order's tick; under a need, it's paused, and ends
    /// cancelled when it resumes with no route, the order's tick gone.
    /// </remarks>
    Unreachable = 4,

    /// <summary>
    /// The site is built already: it holds no <see cref="Construction"/> any more, or never did, taking no work.
    /// </summary>
    AlreadyBuilt = 5,
}
