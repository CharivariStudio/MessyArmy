using Loum.Core;
using Loum.Ecs;

namespace Messy.Game;

/// <summary>
/// Every unit whose running job is a move order (decision 513), where it stands and where it walks: what the walk sends
/// on and completes. Its job alone named, its layer the data's.
/// </summary>
[Active<MoveJob>(Write = true), Read<SimId>, Read<Position>, Read<Walk>]
internal readonly partial struct MoverQuery;
