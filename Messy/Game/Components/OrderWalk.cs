using Loum.Ecs;

namespace Messy.Game;

/// <summary>
/// A unit walking its task's walk (decision 513): given with the walk a <see cref="MoveJob"/> starts or resumes, or a
/// <see cref="BuildJob"/>'s pass sends (<see cref="Systems.ConstructionSystem"/>), taken off when that walk ends as the
/// job would have it (arrived, or the walk refused). A unit holding it with no job on the task layer had its task
/// cancelled (<c>Unassign</c>, a build's site removed), and stops where it is (<see cref="Systems.MovementSystem"/>);
/// one whose task another replaced keeps it, the new task's walk taking over. Held in its table: few units hold it, and
/// the pass finding the strays reads those tables alone.
/// </summary>
[Tag]
internal struct OrderWalk;
