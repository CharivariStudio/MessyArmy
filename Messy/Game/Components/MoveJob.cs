using Loum.Core;
using Loum.Ecs;
using Messy.Game.TraitComponents;

namespace Messy.Game;

/// <summary>
/// The player's move order as a job (decision 513), <c>jobs.move</c>, on the task layer: <see cref="MoveUnit"/> gives it,
/// replacing the unit's task as any order does, and the walk follows it. Under a job above it (a need seen to) it
/// waits, its walk not started or left; once that ends it resumes, sending its unit on again. It completes once the walk
/// it sent ends, and ends cancelled when that walk is refused (<see cref="Systems.MovementSystem"/>). A move works on
/// no target: it's in no crew.
/// </summary>
/// <param name="To">Where it was sent, as the order said.</param>
/// <param name="Seen">The last tick the walk saw it running: one it didn't see the tick before is fresh (just given
/// under a job above, or resumed), and sends its unit on.</param>
/// <param name="Sent">The tick it last sent its unit on, 0 for none: a unit standing elsewhere the tick after had its
/// walk refused.</param>
[State]
[Job(Jobs.Move)]
public record struct MoveJob(Position To, long Seen, long Sent) : IJob
{
    /// <inheritdoc/>
    public readonly SimId Target => default;
}
