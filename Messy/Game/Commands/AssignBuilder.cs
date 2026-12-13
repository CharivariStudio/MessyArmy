using Loum.Core;

namespace Messy.Game.Commands;

/// <summary>
/// The player sets <paramref name="Unit"/> to build <paramref name="Site"/> (#282): a <see cref="BuildJob"/> on the task
/// layer, replacing the unit's task as any order does, the unit going to a spot beside the site's footprint. A unit that
/// isn't a living builder, or a site that isn't a placed building, is a <see cref="CommandRejected"/> with a
/// <see cref="BuilderRefusal"/>, and changes nothing.
/// </summary>
/// <param name="Unit">The unit, by its stable id.</param>
/// <param name="Site">The building site, by its stable id.</param>
[Refusals(typeof(BuilderRefusal))]
public readonly record struct AssignBuilder(SimId Unit, SimId Site);

/// <summary>
/// Why an <see cref="AssignBuilder"/> was rejected: a <see cref="CommandRejected.Reason"/>,
/// as an int.
/// </summary>
public enum BuilderRefusal
{
    /// <summary>
    /// No living unit has that id, or its removal is asked.
    /// </summary>
    NoSuchUnit = 1,

    /// <summary>
    /// The unit lacks a trait <c>jobs.build</c> requires (<c>builder</c>).
    /// </summary>
    NotABuilder = 2,

    /// <summary>
    /// No building placed on the map has that id.
    /// </summary>
    NoSuchSite = 3,

    /// <summary>
    /// No route leads from where the unit stands to the site's spot: its job, started, ends cancelled on the same tick.
    /// A unit seeing to a need waits, its job paused: no route there once it resumes, its job ends cancelled, and no
    /// one is told, the order's tick gone.
    /// </summary>
    Unreachable = 4,

    /// <summary>
    /// The site is built: its progress reached its points (<see cref="Construction"/>).
    /// </summary>
    AlreadyBuilt = 5,
}
