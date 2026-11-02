namespace Loum.Ecs;

/// <summary>
/// An entity: just its Flecs id, 8 bytes, so components can hold one. The id is <c>internal</c> and
/// <see cref="Entity"/> isn't comparable, so nothing can order or save by it (<c>SimId</c> does).
/// Operations go through the world or the sim, never through the entity itself.
/// </summary>
public readonly struct Entity : IEquatable<Entity>
{
    internal readonly ulong Id;

    internal Entity(ulong id) => Id = id;

    /// <summary>No entity: a prefab with no base, an empty slot.</summary>
    public static Entity None => default;

    /// <summary>True for <see cref="None"/>.</summary>
    public bool IsNone => Id == 0;

    /// <summary>The same entity.</summary>
    public bool Equals(Entity other) => Id == other.Id;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Entity other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => Id.GetHashCode();

    /// <summary>The same entity.</summary>
    public static bool operator ==(Entity a, Entity b) => a.Id == b.Id;

    /// <summary>Two different entities.</summary>
    public static bool operator !=(Entity a, Entity b) => a.Id != b.Id;

    /// <summary>"Entity" or "Entity.None": never the id, which nothing may depend on (D6).</summary>
    public override string ToString() => IsNone ? "Entity.None" : "Entity";
}
