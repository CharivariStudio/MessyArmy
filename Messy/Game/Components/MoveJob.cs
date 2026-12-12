using Loum.Core;
using Loum.Ecs;
using Messy.Game.TraitComponents;

namespace Messy.Game;

/// <summary>
/// The player's move order as a job (decision 513), <c>jobs.move</c>, on the task layer: <see cref="MoveUnit"/> gives it,
/// replacing the unit's task as any order does, and the walk follows it. Under a job above it (a need seen to) it
/// waits, its walk not started or left; once that ends it resumes, sending its unit on again, and it completes once the
/// walk it sent ends (<see cref="Systems.Walking"/>). A move works on no target: it's in no crew.
/// </summary>
/// <param name="To">Where it was sent, as the order said.</param>
/// <param name="Seen">The last tick the walk saw it running: one it didn't see the tick before is fresh (just given, or
/// resumed), and sends its unit on.</param>
[State, Job(Jobs.Move)]
public record struct MoveJob(Position To, long Seen) : IJob
{
    /// <inheritdoc/>
    public readonly SimId Target => default;
}
