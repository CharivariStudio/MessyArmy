using Loum.Core;
using Loum.Ecs;
using Messy.Game.TraitComponents;

namespace Messy.Game;

/// <summary>
/// A builder raising a site (#282), <c>jobs.build</c>, on the task layer: <see cref="Commands.AssignBuilder"/> gives it,
/// replacing the unit's task as any order does. Under a job above it (a need seen to) it waits, keeping the trait it
/// grants (<c>building</c>); once that ends it resumes, the unit walking back to its spot (<see cref="Systems.ConstructionSystem"/>).
/// It ends cancelled when its site is removed, the unit stopping where it is as one whose move is cancelled does
/// (<see cref="OrderWalk"/>), or when no route reaches its spot, the unit's walk going on as it was, as a refused order
/// leaves it. It completes when its site is built, every builder's, paused ones too, those walking there stopping where
/// they are. Its target is the site, so the unit is in the site's crew.
/// </summary>
/// <param name="Target">The site it builds.</param>
/// <param name="Spot">Where it stands to build, beside the site's footprint: the point nearest it its unit's kind can
/// stand on, once sent.</param>
/// <param name="Sent">The tick its system sent its unit on the walk it's on, 0 for none, or once it stands at its spot
/// (ticks count from 1): a unit not on its way the tick after had that walk refused.</param>
[State]
[Job(Jobs.Build)]
public record struct BuildJob(SimId Target, Position Spot, long Sent) : IJob;
