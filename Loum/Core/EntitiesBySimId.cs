using System.Runtime.CompilerServices;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// Every entity the sim spawned, by its <see cref="SimId"/> (decision 141): an array indexed by <c>SimId - 1</c>, ids
/// being dense, so a lookup is one read, no hash and no native call. The <see cref="Spawning"/> system's, written as
/// the start spawns, as its slot spawns and removes, and by a load once its units are spawned. It's no sim state:
/// derived from the entities' <see cref="SimId"/> components, never saved, filled again by a load; and read by lookup
/// only (D2), so no order of it reaches a result.
/// </summary>
/// <remarks>
/// It grows by doubling as ids are given, 8 bytes for every id ever given, a removed id's slot left none, so a load's
/// room counts it by the ids the saved counter gave (decision 509, <see cref="BytesFor"/>). Paging or compacting it,
/// which decision 141 allows at a save, waits until a run shows the memory matters.
/// </remarks>
internal sealed class EntitiesBySimId
{
    private Entity[] _entities = [];

    /// <summary>The most ids it holds, an array's most: past them it needs decision 141's paging.</summary>
    public static long MostIds => Array.MaxLength;

    /// <summary>
    /// The bytes it takes holding every id up to <paramref name="highest"/>, a slot each whatever is alive: what a load's
    /// room counts beside the units (decision 509).
    /// </summary>
    /// <exception cref="OverflowException">The bytes are past a long.</exception>
    public static long BytesFor(long highest) => checked(Math.Max(highest, 0) * Unsafe.SizeOf<Entity>());

    /// <summary>
    /// The entity written for <paramref name="id"/>; none for an id never given, removed, or 0. Unchecked against the
    /// world: <see cref="Spawning.Find"/> checks the entity still holds it.
    /// </summary>
    public Entity EntityOf(SimId id) =>
        id.Value > 0 && id.Value <= _entities.Length ? _entities[id.Value - 1] : Entity.None;

    /// <summary>Makes room for every id up to <paramref name="highest"/> at once: the start's, or a load's.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="highest"/> is past the most an array holds.</exception>
    public void Reserve(long highest)
    {
        if (highest <= _entities.Length)
            return;
        if (highest > MostIds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(highest),
                highest,
                "The SimId lookup holds an array's most ids: past them it needs decision 141's paging."
            );
        }
        Array.Resize(ref _entities, (int)Math.Min(Math.Max(_entities.Length * 2L, highest), MostIds));
    }

    /// <summary>Writes <paramref name="entity"/> as the entity of <paramref name="id"/>, a spawn's, from 1.</summary>
    /// <exception cref="ArgumentOutOfRangeException">As <see cref="Reserve"/>'s.</exception>
    public void Add(SimId id, Entity entity)
    {
        Reserve(id.Value);
        _entities[id.Value - 1] = entity;
    }

    /// <summary>Writes each of <paramref name="entities"/> as the entity of the id at its place in <paramref name="ids"/>: a batch's.</summary>
    /// <exception cref="ArgumentOutOfRangeException">As <see cref="Reserve"/>'s.</exception>
    public void Add(ReadOnlySpan<SimId> ids, ReadOnlySpan<Entity> entities)
    {
        for (var i = 0; i < ids.Length; i++)
            Add(ids[i], entities[i]);
    }

    /// <summary>Leaves <paramref name="id"/> with no entity: a removal's, the id never given again (decision 139).</summary>
    public void Remove(SimId id)
    {
        if (id.Value > 0 && id.Value <= _entities.Length)
            _entities[id.Value - 1] = Entity.None;
    }
}
