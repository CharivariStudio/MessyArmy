using Loum.Core;
using Loum.Ecs;

namespace Messy.Game.Queries;

/// <summary>
/// Every entity that stands without <c>mobile</c>'s <see cref="Mobile"/>, a building's, with its construction when it's
/// a site still to build (#382): where the map's system finds the building a tile's footprint is, by its point, to
/// answer <see cref="Commands.At"/>. Read-only, as a query's handler reads.
/// </summary>
[Read<SimId>, Read<Position>, Read<Construction>(Optional = true), Without<Mobile>]
internal readonly partial struct StandingSiteQuery;
