using Loum.Core;
using Loum.Ecs;

namespace Messy.Game;

/// <summary>
/// Every unit walking a move order's walk whose order is gone (decision 513), cancelled or replaced by another task:
/// what the walk stops.
/// </summary>
[Read<SimId>, Read<Position>, Write<Walk>, With<OrderWalk>, Without<MoveJob>]
internal readonly partial struct StrayQuery;
