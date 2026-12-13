using Loum.Core;
using Loum.Ecs;

namespace Messy.Game.Queries;

/// <summary>
/// Every site under construction (#282): a placed building holding its <c>constructible</c> construction, taken off once
/// built. What the pass adds its builders' rates to, and what an order reads: a building not in it is built.
/// </summary>
[Read<SimId>, Write<Construction>]
internal readonly partial struct SiteQuery;
