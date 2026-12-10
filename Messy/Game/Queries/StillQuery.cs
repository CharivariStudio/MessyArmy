using Loum.Core;
using Loum.Ecs;

namespace Messy.Game;

/// <summary>Every unit that isn't mobile: what a rejected order is told apart by.</summary>
[Read<SimId>, Without<Mobile>]
internal readonly partial struct StillQuery;
