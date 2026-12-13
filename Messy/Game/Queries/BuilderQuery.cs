using Loum.Core;
using Loum.Ecs;
using Messy.Game.TraitComponents;

namespace Messy.Game.Queries;

/// <summary>
/// Every unit building (#282): its build job active, <c>With&lt;Active.Task&gt;</c> (decision 513), so a builder paused
/// under a need isn't in it; where it stands and walks, and how it moves.
/// </summary>
[Active<BuildJob>(Write = true), Read<SimId>, Read<Position>, Read<Walk>, Read<Mobile>, Read<Builder>(Optional = true)]
internal readonly partial struct BuilderQuery;
