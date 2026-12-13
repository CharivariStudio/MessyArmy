using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;

namespace Messy.Game;

/// <summary>
/// A site built (#282): its progress reached its points,
/// its builders' jobs completed.
/// The <c>on_built</c> hooks of its
/// building fire on it (decision 342).
/// </summary>
/// <param name="Site">The building, by its stable id.</param>
/// <param name="Building">Its entity: what its hooks fire on.</param>
[HookEvent("built")]
public readonly record struct SiteBuilt(SimId Site, Entity Building) : IHookEvent
{
    /// <inheritdoc/>
    public Entity Subject => Building;
}
