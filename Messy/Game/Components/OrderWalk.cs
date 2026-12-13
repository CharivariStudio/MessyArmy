using Loum.Ecs;

namespace Messy.Game;

/// <summary>
/// A unit walking a move order's walk (decision 513): given with the walk a <see cref="MoveJob"/> starts or resumes,
/// taken off when that job ends through the walk (arrived, or its walk refused). A unit holding it with no move order
/// had its order cancelled (<c>Unassign</c>) or replaced by another task, and stops where it is
/// (<see cref="Systems.Walking"/>). Held in its table: few units hold it, and the pass finding the strays reads those
/// tables alone.
/// </summary>
[Tag]
internal struct OrderWalk;
