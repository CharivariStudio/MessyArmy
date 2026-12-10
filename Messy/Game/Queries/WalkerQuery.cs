using Loum.Core;
using Loum.Ecs;

namespace Messy.Game;

/// <summary>Every mobile unit: where it is and where it walks.</summary>
[Read<SimId>, Write<Position>, Write<Walk>, Read<Mobile>]
internal readonly partial struct WalkerQuery;
