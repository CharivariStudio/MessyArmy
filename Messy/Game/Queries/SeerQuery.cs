using Loum.Core;
using Loum.Ecs;

namespace Messy.Game;

/// <summary>Every unit seeing to a need (decision 513), its job running or not: what a load's need layer is filled from.</summary>
[Read<ImproveNeedJob>, Read<SimId>]
internal readonly partial struct SeerQuery;
