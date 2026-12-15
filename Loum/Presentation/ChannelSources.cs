using Loum.Core;
using Loum.Ecs;

namespace Loum.Presentation;

/// <summary>
/// One stat's value, in sim units (hundredths, decision 284), of every unit holding it: a channel the sim has today,
/// for the snapshot's own tests until m2b generates <c>Channels.*</c> for presenters. A restart keeps its stat's
/// entity, the one of the world it was made on (#403): the tests restart on the same data.
/// </summary>
internal sealed class StatSource(Entity stat) : IChannelSource<int>
{
    /// <inheritdoc/>
    public QueryBuilder Terms(QueryBuilder query) => query.With<StatValue>(stat, Access.Read);

    /// <inheritdoc/>
    public void Read(Query.Chunk chunk, Span<int> values) => chunk.Ints<StatValue>(1).CopyTo(values);
}

/// <summary>
/// Each unit's template (#104): the entry it was spawned from, as its number in <see cref="ContentLooks"/>, whose
/// <c>is</c> chain and looks a presenter reads. Every row of a chunk comes from one prefab.
/// </summary>
internal sealed class TemplateSource(IReadOnlyDictionary<Entity, int> templates) : IChannelSource<int>
{
    /// <inheritdoc/>
    public QueryBuilder Terms(QueryBuilder query) => query.Optional<OwnPrefab>(Access.Read);

    /// <inheritdoc/>
    public void Read(Query.Chunk chunk, Span<int> values) =>
        values.Fill(
            chunk.IsSet(1) && templates.TryGetValue(chunk.Shared<OwnPrefab>(1).Prefab, out var template)
                ? template
                : ContentLooks.None
        );

    /// <inheritdoc/>
    public IChannelSource<int> For(RunningGame game, SnapshotSlots slots) => new TemplateSource(game.Looks.Templates);
}

/// <summary>
/// A game's component of every entity with a <see cref="SimId"/> holding it (#104), as the world holds it: a unit's
/// position, say. Owned by each row, never shared.
/// </summary>
internal sealed class ComponentSource<T> : IChannelSource<T>
    where T : unmanaged
{
    /// <inheritdoc/>
    public QueryBuilder Terms(QueryBuilder query) => query.With<T>(Access.Read, Source.Self);

    /// <inheritdoc/>
    public void Read(Query.Chunk chunk, Span<T> values) => chunk.ReadField<T>(1).CopyTo(values);
}
