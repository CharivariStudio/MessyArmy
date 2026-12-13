using Loum.Core;
using Loum.Ecs;

namespace Messy.Game;

/// <summary>
/// Every unit walking its task's walk (decision 513), a move order's or a build's: what the walk stops once that task is
/// gone, cancelled with none on its layer since, which the jobs' index says.
/// </summary>
[Read<SimId>, Read<Position>, Write<Walk>, With<OrderWalk>]
internal readonly partial struct StrayQuery;
