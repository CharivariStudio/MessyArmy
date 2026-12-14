using Loum.Core;
using Loum.Ecs;

namespace Messy.Game.Systems;

/// <summary>
/// Every entity that stands without <c>mobile</c>'s <see cref="Mobile"/>: where RemoveBuilding reads a building's
/// point, once SpawnSystem's <c>EntryOf</c> said the id is a building's. A unit never is one, so the pass skips the walkers.
/// </summary>
[Read<SimId>, Read<Position>, Without<Mobile>]
internal readonly partial struct StandingQuery;
